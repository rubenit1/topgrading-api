using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Candidate;

/// <summary>The person. Persists across processes; the DPI identifies them.</summary>
public sealed record CandidateDto
{
    public int       Id               { get; init; }
    public string    NationalId       { get; init; } = string.Empty;
    public string    FullName         { get; init; } = string.Empty;
    public string    Email            { get; init; } = string.Empty;
    public long      ApplicationCount { get; init; }
    /// <summary>Applications still open for writing — the candidate can fill these in.</summary>
    public long      OpenCount        { get; init; }
    public DateTime? LastActivityAt   { get; init; }
    public bool      Active           { get; init; }
}

/// <summary>
/// Enrolment is one operation: find the person by DPI or create them, then attach them to the
/// vacancy. Two separate calls would allow a candidate with no process, or two accounts for the
/// same person if two recruiters acted at once.
/// </summary>
public sealed record EnrolCandidateDto
{
    /// <summary>DPI — 13 digits in Guatemala. It is what makes a returning candidate the same person.</summary>
    [Required, RegularExpression(@"^\d{13}$", ErrorMessage = "The DPI must be 13 digits.")]
    public string NationalId { get; init; } = string.Empty;

    [Required, MaxLength(200)]
    public string FullName { get; init; } = string.Empty;

    [Required, EmailAddress, MaxLength(254)]
    public string Email { get; init; } = string.Empty;

    [Required, Range(1, int.MaxValue)]
    public int VacancyId { get; init; }
}

public sealed record UpdateContactDto
{
    [Required, MaxLength(200)]
    public string FullName { get; init; } = string.Empty;

    /// <summary>
    /// Changing this is a security event: whoever controls the address controls the account
    /// through the password-reset flow. The operation revokes every live session and is audited.
    /// </summary>
    [Required, EmailAddress, MaxLength(254)]
    public string Email { get; init; } = string.Empty;
}

/// <summary>
/// The generated password is absent on purpose — it only ever travels by e-mail.
/// <see cref="CredentialsSent"/> is false for a returning candidate, who keeps the account
/// and the password they already have.
/// </summary>
public sealed record EnrolResultDto
{
    public int    CandidateId     { get; init; }
    public int    ApplicationId   { get; init; }
    public bool   CredentialsSent { get; init; }
    public string Message         { get; init; } = string.Empty;
}

public sealed record CreateCandidateDto
{
    [Required, RegularExpression(@"^\d{13}$", ErrorMessage = "The DPI must be 13 digits.")]
    public string NationalId { get; init; } = string.Empty;

    [Required, MaxLength(200)]
    public string FullName { get; init; } = string.Empty;

    [Required, EmailAddress, MaxLength(254)]
    public string Email { get; init; } = string.Empty;
}

public sealed record CreateCandidateResultDto
{
    public int    CandidateId     { get; init; }
    public bool   CredentialsSent { get; init; }
    public string Message         { get; init; } = string.Empty;
}
