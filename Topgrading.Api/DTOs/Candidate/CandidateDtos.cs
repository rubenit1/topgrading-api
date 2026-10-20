using System.ComponentModel.DataAnnotations;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.DTOs.Candidate;

/// <summary>
/// One row of the candidate listing. Carries only the LAST FOUR DIGITS of the document, never the
/// whole one: a paged listing that returned complete DPIs would hand over the identity document of
/// the entire roster in a single call. Four digits are enough to tell two similar names apart and
/// identify nobody on their own. The complete number lives in <see cref="CandidateDto"/>, which
/// only the audited single-record read returns.
/// </summary>
public sealed record CandidateListItemDto
{
    public int       Id                { get; init; }
    public string    NationalIdLast4   { get; init; } = string.Empty;
    public string    FullName          { get; init; } = string.Empty;
    public string    Email             { get; init; } = string.Empty;
    public long      ApplicationCount  { get; init; }
    public long      OpenCount         { get; init; }
    public DateTime? LastActivityAt    { get; init; }
    public bool      Active            { get; init; }
}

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
    public string?   PhotoUrl         { get; init; }
}

/// <summary>
/// Enrolment is one operation: find the person by DPI or create them, then attach them to the
/// vacancy. Two separate calls would allow a candidate with no process, or two accounts for the
/// same person if two recruiters acted at once.
/// </summary>
public sealed record EnrolCandidateDto
{
    /// <summary>DPI — 13 digits in Guatemala. It is what makes a returning candidate the same person.</summary>
    [Required, NationalId]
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
/// Tres preguntas distintas que la pantalla tiene que poder contestar por separado:
/// <see cref="IsNewPerson"/>, si se creó la persona tipeada o el DPI ya era de alguien (en ese caso
/// <see cref="FullName"/> es el nombre guardado, no el escrito); <see cref="CredentialsIssued"/>,
/// si se generó una contraseña (persona nueva, o existente que nunca entró y con la temporal
/// vencida); y <see cref="CredentialsSent"/>, si el correo con esa contraseña de verdad salió.
/// </summary>
public sealed record EnrolResultDto
{
    public int    CandidateId       { get; init; }
    public int    ApplicationId     { get; init; }
    public bool   IsNewPerson       { get; init; }
    public string FullName          { get; init; } = string.Empty;
    public bool   CredentialsIssued { get; init; }
    public bool   CredentialsSent   { get; init; }
    public string Message           { get; init; } = string.Empty;
}

public sealed record CreateCandidateDto
{
    [Required, NationalId]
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
