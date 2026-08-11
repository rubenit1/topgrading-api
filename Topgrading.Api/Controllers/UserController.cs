using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.User;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;
using Topgrading.Api.Services;

namespace Topgrading.Api.Controllers;

/// <summary>Internal staff accounts. Candidates are created through the candidate flow.</summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthPolicy.AdminOnly)]
public sealed class UserController : ApiControllerBase
{
    private readonly AppUserRepo _users;
    private readonly AuthRepo _auth;
    private readonly PasswordService _passwords;
    private readonly IConfiguration _config;
    private readonly ILogger<UserController> _logger;

    public UserController(AppUserRepo users, AuthRepo auth, PasswordService passwords,
                          IConfiguration config, ILogger<UserController> logger)
    {
        _users     = users;
        _auth      = auth;
        _passwords = passwords;
        _config    = config;
        _logger    = logger;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<UserDto>>> List([FromQuery] string? roleCode)
        => Ok(await _users.ListAsync(roleCode));

    [HttpGet("{id:int}")]
    public async Task<ActionResult<UserDto>> Get(int id)
        => await _users.GetAsync(id) is { } user
            ? Ok(user)
            : Problem(ErrorCode.NotFound, "Not found");

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] UserCreateDto dto)
    {
        var credential = _passwords.GenerateCredential(GeneratedPasswordLifetime);

        var (result, id) = await _users.CreateAsync(
            dto.FullName, dto.Email, credential.Hash, dto.RoleCode,
            mustChange: true, passwordExpiresAt: credential.ExpiresAt, actorId: CurrentUserId);

        if (!Succeeded(result)) return Problem(result);

        // TODO(mail): deliver credential.Plain by e-mail. It is never returned in the response.
        _logger.LogInformation("Staff account {UserId} created by {ActorId}", id, CurrentUserId);
        await _auth.WriteAuditAsync(CurrentUserId, AuditAction.UserCreated, AuditEntity.AppUser, id, ClientIp);

        return CreatedAtAction(nameof(Get), new { id }, new { id, message = result.Message });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UserUpdateDto dto)
    {
        // Changing your own role is how a sole admin demotes themselves and locks everyone out
        // of user management for good — there is no API path back.
        if (id == CurrentUserId && dto.RoleCode is not null)
            return Problem(ErrorCode.BusinessRule, "Cannot change your own role");

        var result = await _users.UpdateAsync(id, dto.FullName, dto.Email, dto.RoleCode, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(CurrentUserId, AuditAction.UserUpdated, AuditEntity.AppUser, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Deactivate(int id)
    {
        // Locking yourself out of the only admin account is not a recoverable mistake.
        if (id == CurrentUserId)
            return Problem(ErrorCode.BusinessRule, "Cannot deactivate your own account");

        var result = await _users.DeactivateAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(CurrentUserId, AuditAction.UserDeactivated, AuditEntity.AppUser, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    /// <summary>
    /// Admin-initiated reset for any account, staff included. Generates a password directly
    /// instead of a reset link, so there is nothing to intercept.
    /// </summary>
    [HttpPost("{id:int}/reset-password")]
    public async Task<IActionResult> ResetPassword(int id)
    {
        var credential = _passwords.GenerateCredential(GeneratedPasswordLifetime);

        var result = await _auth.AdminResetPasswordAsync(
            id, credential.Hash, credential.ExpiresAt, CurrentUserId);

        if (!Succeeded(result)) return Problem(result);

        // TODO(mail): deliver credential.Plain by e-mail. Never returned, never logged.
        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.PasswordResetByAdmin, AuditEntity.AppUser, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    private TimeSpan GeneratedPasswordLifetime =>
        TimeSpan.FromHours(_config.GetValue("GeneratedPassword:ExpiryHours", 72));
}
