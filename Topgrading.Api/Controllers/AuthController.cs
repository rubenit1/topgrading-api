using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Topgrading.Api.DTOs.Auth;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;
using Topgrading.Api.Services;

namespace Topgrading.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[EnableRateLimiting(RateLimitPolicy.Auth)]
public sealed class AuthController : ApiControllerBase
{
    /// <summary>
    /// __Host- forces Secure, pins the cookie to this exact host and stops a subdomain from
    /// overwriting it. SameSite=Strict works because the frontend proxies /api to this API,
    /// so browser and API are same-site.
    /// </summary>
    private const string RefreshCookie = "__Host-refresh_token";

    private readonly AuthRepo _repo;
    private readonly JwtService _jwt;
    private readonly PasswordService _passwords;
    private readonly IConfiguration _config;
    private readonly ILogger<AuthController> _logger;

    /// <summary>
    /// For work that outlives the response. A scoped repository cannot be used after the request
    /// ends: its connection is disposed with the request scope.
    /// </summary>
    private readonly IServiceScopeFactory _scopes;

    public AuthController(AuthRepo repo, JwtService jwt, PasswordService passwords,
                          IConfiguration config, ILogger<AuthController> logger,
                          IServiceScopeFactory scopes)
    {
        _repo      = repo;
        _jwt       = jwt;
        _passwords = passwords;
        _config    = config;
        _logger    = logger;
        _scopes    = scopes;
    }

    // ---------------------------------------------------------------- login

    [HttpPost("login"), AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequestDto dto)
    {
        var user = await _repo.GetLoginAsync(dto.Email);

        // Unknown account: burn the same CPU a real verification would, so timing does not
        // reveal which e-mails are registered.
        if (user is null)
        {
            _passwords.BurnVerification();
            await _repo.WriteAuditAsync(null, AuditAction.LoginFailed, ip: ClientIp, userAgent: ClientUserAgent);
            return InvalidCredentials();
        }

        var locked          = user.LockedUntil is not null && user.LockedUntil > DateTime.UtcNow;
        var passwordExpired = user.PasswordExpiresAt is not null && user.PasswordExpiresAt <= DateTime.UtcNow;
        var passwordOk      = _passwords.Verify(dto.Password, user.PasswordHash);

        if (!passwordOk || locked || !user.Active || passwordExpired)
        {
            // Only a genuinely wrong password counts. The database also refuses to extend a
            // lockout that is already running — without that, anyone knowing an e-mail address
            // could keep the account locked indefinitely with garbage passwords.
            if (!passwordOk)
                await RegisterFailureAsync(user.Id);

            await _repo.WriteAuditAsync(user.Id, AuditAction.LoginFailed, ip: ClientIp, userAgent: ClientUserAgent);
            return InvalidCredentials();
        }

        await _repo.RegisterLoginResultAsync(user.Id, true, MaxAttempts, BaseLockoutMinutes);
        await IssueRefreshCookieAsync(user.Id);
        await _repo.WriteAuditAsync(user.Id, AuditAction.LoginOk, ip: ClientIp, userAgent: ClientUserAgent);

        return Ok(new LoginResponseDto
        {
            AccessToken        = _jwt.CreateAccessToken(user.Id, user.RoleCode, user.MustChangePassword),
            ExpiresInSeconds   = _jwt.AccessTokenMinutes * 60,
            FullName           = user.FullName,
            Role               = user.RoleCode,
            MustChangePassword = user.MustChangePassword
        });
    }

    // ---------------------------------------------------------------- refresh

    [HttpPost("refresh"), AllowAnonymous]
    public async Task<IActionResult> Refresh()
    {
        if (!Request.Cookies.TryGetValue(RefreshCookie, out var presented) || string.IsNullOrEmpty(presented))
            return Problem(ErrorCode.InvalidRefreshToken, "Invalid session");

        var newToken   = _passwords.GenerateToken();
        var expiresAt  = DateTime.UtcNow.AddDays(_jwt.RefreshTokenDays);
        var rotation   = await _repo.RotateRefreshAsync(
            _passwords.HashToken(presented), _passwords.HashToken(newToken), expiresAt);

        if (rotation.Code is not null)
        {
            ClearRefreshCookie();

            if (rotation.ReuseDetected)
            {
                // The whole family was just revoked by the database. This is the signal that a
                // token was stolen and replayed, so it must be visible in the audit trail.
                _logger.LogWarning("Refresh token reuse detected for user {UserId}", rotation.AppUserId);
                await _repo.WriteAuditAsync(rotation.AppUserId, AuditAction.RefreshReuseDetected,
                                            ip: ClientIp, userAgent: ClientUserAgent);
            }

            return Problem(ErrorCode.InvalidRefreshToken, "Invalid session");
        }

        // The cookie goes out first: the database already rotated, so if anything below fails the
        // client must still hold the new token — otherwise the next refresh looks like a replay
        // and revokes the whole family over a transient error.
        SetRefreshCookie(newToken, expiresAt);

        // The claim is re-stamped from the database on every issue: copying it from the previous
        // token would silently disable the first-login password lock.
        var user = await _repo.GetLoginByIdAsync(rotation.AppUserId!.Value);
        if (user is null) return Problem(ErrorCode.InvalidRefreshToken, "Invalid session");

        await _repo.WriteAuditAsync(rotation.AppUserId, AuditAction.Refresh, ip: ClientIp);

        return Ok(new LoginResponseDto
        {
            AccessToken        = _jwt.CreateAccessToken(user.Id, user.RoleCode, user.MustChangePassword),
            ExpiresInSeconds   = _jwt.AccessTokenMinutes * 60,
            FullName           = user.FullName,
            Role               = user.RoleCode,
            MustChangePassword = user.MustChangePassword
        });
    }

    // ---------------------------------------------------------------- logout

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await _repo.RevokeTokensAsync(CurrentUserId, RevokeReason.Logout);
        ClearRefreshCookie();
        await _repo.WriteAuditAsync(CurrentUserId, AuditAction.Logout, ip: ClientIp);

        return NoContent();
    }

    // ---------------------------------------------------------------- change password

    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordDto dto)
    {
        var user = await _repo.GetLoginByIdAsync(CurrentUserId);

        if (user is null || !_passwords.Verify(dto.CurrentPassword, user.PasswordHash))
            return InvalidCredentials();

        if (!_passwords.IsAcceptable(dto.NewPassword, user.PasswordHash, out var reason))
            return Problem(ErrorCode.WeakPassword, "Password rejected", reason);

        var result = await _repo.ChangePasswordAsync(CurrentUserId, _passwords.Hash(dto.NewPassword));
        if (!Succeeded(result)) return Problem(result);

        ClearRefreshCookie();
        await _repo.WriteAuditAsync(CurrentUserId, AuditAction.PasswordChanged, ip: ClientIp);

        // Every session is gone by design: a stolen one must not outlive the change meant to cut it.
        return NoContent();
    }

    // ---------------------------------------------------------------- self-service reset

    [HttpPost("forgot-password"), AllowAnonymous]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto)
    {
        var token   = _passwords.GenerateToken();
        var expires = DateTime.UtcNow.AddMinutes(_config.GetValue("PasswordReset:TokenExpiryMinutes", 60));

        var result = await _repo.CreateResetTokenAsync(
            dto.Email, _passwords.HashToken(token), expires, ClientIp);

        if (result.AppUserId is not null)
        {
            // TODO(mail): deliver `token` by e-mail. Never log it and never return it.
            _logger.LogInformation("Password reset requested for user {UserId}", result.AppUserId);

            // Deliberately not awaited. Auditing only happens when the account exists, so awaiting
            // it would make an existing address take one extra database round trip to answer —
            // the body would be identical and the timing would not, which is the same oracle by
            // another channel. OWASP asks for a consistent response time, not just a consistent
            // message. Failures are swallowed on purpose: the caller must not learn anything from
            // them, and the request itself is already recorded by the reset token row.
            var userId = result.AppUserId;
            var ip     = ClientIp;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var repo = scope.ServiceProvider.GetRequiredService<AuthRepo>();
                    await repo.WriteAuditAsync(userId, AuditAction.PasswordResetRequested, ip: ip);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Audit for password reset request failed");
                }
            });
        }

        // Identical answer either way: branching here would turn this into an account oracle.
        return Accepted();
    }

    [HttpPost("reset-password"), AllowAnonymous]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto)
    {
        // The current hash is unknown here (the token identifies the user, not the session), so
        // only the policy rules that do not need it apply.
        if (!_passwords.IsAcceptable(dto.NewPassword, currentHash: null, out var reason))
            return Problem(ErrorCode.WeakPassword, "Password rejected", reason);

        var result = await _repo.ConsumeResetTokenAsync(
            _passwords.HashToken(dto.Token), _passwords.Hash(dto.NewPassword));

        if (!Succeeded(new ProcMsg(result.Message, result.Code)))
            return Problem(ErrorCode.InvalidResetToken, "Invalid or expired link");

        await _repo.WriteAuditAsync(result.AppUserId, AuditAction.PasswordResetCompleted, ip: ClientIp);

        return NoContent();
    }

    // ---------------------------------------------------------------- helpers

    private short MaxAttempts        => _config.GetValue<short>("Lockout:MaxFailedAttempts", 5);
    private short BaseLockoutMinutes => _config.GetValue<short>("Lockout:BaseLockoutMinutes", 5);

    private Task RegisterFailureAsync(int userId) =>
        _repo.RegisterLoginResultAsync(userId, false, MaxAttempts, BaseLockoutMinutes);

    /// <summary>One generic answer for every failure: wrong password, unknown, inactive, locked or expired.</summary>
    private ObjectResult InvalidCredentials() =>
        Problem(ErrorCode.InvalidCredentials, "Invalid credentials");

    private async Task IssueRefreshCookieAsync(int userId)
    {
        var token     = _passwords.GenerateToken();
        var expiresAt = DateTime.UtcNow.AddDays(_jwt.RefreshTokenDays);

        await _repo.IssueRefreshAsync(userId, _passwords.HashToken(token), expiresAt);
        SetRefreshCookie(token, expiresAt);
    }

    private void SetRefreshCookie(string token, DateTime expiresAt) =>
        Response.Cookies.Append(RefreshCookie, token, CookieOptions(expiresAt));

    /// <summary>
    /// The deletion must carry the same attributes as the original. A __Host- cookie is rejected
    /// by the browser unless the Set-Cookie has Secure and Path=/, so a bare Delete() is silently
    /// discarded and the cookie survives logout.
    /// </summary>
    private void ClearRefreshCookie() =>
        Response.Cookies.Delete(RefreshCookie, CookieOptions(expiresAt: null));

    private static CookieOptions CookieOptions(DateTime? expiresAt) => new()
    {
        HttpOnly = true,
        Secure   = true,
        SameSite = SameSiteMode.Strict,
        Path     = "/",              // required by the __Host- prefix
        Expires  = expiresAt
    };
}
