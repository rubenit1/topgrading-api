namespace Topgrading.Api.Helpers;

/// <summary>
/// Named role policies. Staff endpoints do not use these: they name a permission code from
/// <c>Constants/Perm.cs</c>, so access follows the role matrix plus per-user overrides.
/// AdminOnly and Staff were removed on purpose — a new endpoint must pick a permission.
/// </summary>
public static class AuthPolicy
{
    public const string CandidateOnly = nameof(CandidateOnly);
}

/// <summary>Role codes as stored in the <c>role</c> table.</summary>
public static class RoleCode
{
    public const string Admin     = "ADMIN";
    public const string Recruiter = "RECRUITER";
    public const string Candidate = "CANDIDATE";
}

/// <summary>Named rate-limiting policies.</summary>
public static class RateLimitPolicy
{
    /// <summary>Tighter budget for the anonymous surface: login, refresh, forgot/reset password.</summary>
    public const string Auth = "auth";
}

/// <summary>Custom JWT claim types.</summary>
public static class AppClaim
{
    /// <summary>Present and "true" while the user must change a system-generated password.</summary>
    public const string PasswordChangeRequired = "pwd_change_required";
}
