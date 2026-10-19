using System.Data;
using Dapper;
using Npgsql;

namespace Topgrading.Api.Repositories;

/// <summary>Result shape shared by every mutating function: null/&lt;400 code means success.</summary>
public sealed record ProcMsg(string? Message, int? Code);

public sealed record LoginRow(
    int       Id,
    string    FullName,
    string    Email,
    string?   PasswordHash,
    string    RoleCode,
    bool      MustChangePassword,
    DateTime? PasswordExpiresAt,
    bool      Active,
    short     FailedLoginCount,
    DateTime? LockedUntil);

/// <summary>Lo que el usuario ve de sí mismo en <c>GET /api/auth/me</c>; sin hash ni correo.</summary>
public sealed record ProfileRow(string FullName, string RoleCode, bool MustChangePassword);

public sealed record RotateResult(string? Message, int? Code, int? AppUserId, bool ReuseDetected);
public sealed record ResetTokenResult(string? Message, int? Code, int? AppUserId, string? FullName);
public sealed record ConsumeResult(string? Message, int? Code, int? AppUserId);

public sealed class AuthRepo
{
    private readonly string _cs;

    public AuthRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    public async Task<LoginRow?> GetLoginAsync(string email)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<LoginRow>(
            "SELECT * FROM fn_auth_get_login(@email)", new { email });
    }

    public async Task<LoginRow?> GetLoginByIdAsync(int userId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<LoginRow>(
            "SELECT * FROM fn_auth_get_login_by_id(@userId)", new { userId });
    }

    /// <summary>Null para una cuenta inexistente o desactivada.</summary>
    public async Task<ProfileRow?> GetProfileAsync(int userId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<ProfileRow>(
            "SELECT full_name, role_code, must_change_password FROM fn_auth_get_profile(@userId)",
            new { userId });
    }

    public async Task RegisterLoginResultAsync(int userId, bool success, short maxAttempts, short baseMinutes)
    {
        using var conn = Open();
        await conn.ExecuteAsync(
            "SELECT * FROM fn_auth_register_login_result(@userId, @success, @maxAttempts, @baseMinutes)",
            new { userId, success, maxAttempts, baseMinutes });
    }

    public async Task IssueRefreshAsync(int userId, string tokenHash, DateTime expiresAt)
    {
        using var conn = Open();
        await conn.ExecuteAsync(
            "SELECT * FROM fn_auth_issue_refresh(@userId, @tokenHash, @expiresAt)",
            new { userId, tokenHash, expiresAt });
    }

    public async Task<RotateResult> RotateRefreshAsync(string oldHash, string newHash, DateTime expiresAt)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<RotateResult>(
            "SELECT * FROM fn_auth_rotate_refresh(@oldHash, @newHash, @expiresAt)",
            new { oldHash, newHash, expiresAt }))!;
    }

    public async Task RevokeTokensAsync(int userId, string reason)
    {
        using var conn = Open();
        await conn.ExecuteAsync(
            "SELECT * FROM fn_auth_revoke_tokens(@userId, @reason)", new { userId, reason });
    }

    public async Task<ProcMsg> ChangePasswordAsync(int userId, string newHash)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_auth_change_password(@userId, @newHash)", new { userId, newHash }))!;
    }

    public async Task<ProcMsg> AdminResetPasswordAsync(int targetId, string newHash, DateTime expiresAt, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_auth_admin_reset_password(@targetId, @newHash, @expiresAt, @actorId)",
            new { targetId, newHash, expiresAt, actorId }))!;
    }

    /// <summary>Restricted to candidate accounts by the SQL function itself.</summary>
    public async Task<ProcMsg> ResendCandidateCredentialsAsync(
        int targetId, string newHash, DateTime expiresAt, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_auth_resend_candidate_credentials(@targetId, @newHash, @expiresAt, @actorId)",
            new { targetId, newHash, expiresAt, actorId }))!;
    }

    public async Task<ResetTokenResult> CreateResetTokenAsync(
        string email, string tokenHash, DateTime expiresAt, string? ip)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ResetTokenResult>(
            "SELECT * FROM fn_auth_create_reset_token(@email, @tokenHash, @expiresAt, @ip)",
            new { email, tokenHash, expiresAt, ip }))!;
    }

    public async Task<ConsumeResult> ConsumeResetTokenAsync(string tokenHash, string newHash)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ConsumeResult>(
            "SELECT * FROM fn_auth_consume_reset_token(@tokenHash, @newHash)",
            new { tokenHash, newHash }))!;
    }

    public async Task WriteAuditAsync(
        int? userId, string action, string? entityName = null, int? entityId = null,
        string? ip = null, string? userAgent = null)
    {
        using var conn = Open();
        await conn.ExecuteAsync(
            @"SELECT * FROM fn_audit_write(@userId, @action, @entityName, @entityId, @ip, @userAgent, NULL)",
            new { userId, action, entityName, entityId, ip, userAgent });
    }
}
