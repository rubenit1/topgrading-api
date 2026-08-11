namespace Topgrading.Api.Helpers;

/// <summary>
/// Named authorization policies. Endpoints reference these constants, never role strings,
/// so a rename cannot silently open access.
/// </summary>
public static class AuthPolicy
{
    public const string AdminOnly     = nameof(AdminOnly);
    public const string Staff         = nameof(Staff);      // Admin + Recruiter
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
