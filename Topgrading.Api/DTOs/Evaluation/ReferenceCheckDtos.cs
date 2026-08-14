using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Evaluation;

/// <summary>
/// Reference check (TORC) recorded by the recruiter alongside declared supervisor info.
/// </summary>
public sealed record ReferenceCheckDto
{
    public int       JobId                     { get; init; }
    public short     SortOrder                 { get; init; }
    public string    CompanyName               { get; init; } = string.Empty;
    public string    PositionName              { get; init; } = string.Empty;
    public DateOnly  StartDate                 { get; init; }
    public DateOnly? EndDate                   { get; init; }
    public string    DeclaredSupervisorName    { get; init; } = string.Empty;
    public string    DeclaredSupervisorTitle   { get; init; } = string.Empty;
    public string?   DeclaredSupervisorPhone   { get; init; }
    public string?   DeclaredSupervisorEmail   { get; init; }
    public string    DeclaredRatingCode        { get; init; } = string.Empty;
    public string    DeclaredRatingLabel       { get; init; } = string.Empty;
    public string    DeclaredRatingColorHex    { get; init; } = string.Empty;

    public int?      ReferenceCheckId          { get; init; }
    public string    OutcomeCode               { get; init; } = "P";
    public string    OutcomeLabel              { get; init; } = "Pendiente";
    public DateTime? ContactedAt               { get; init; }
    public string?   VerifiedRatingCode        { get; init; }
    public string?   VerifiedRatingLabel       { get; init; }
    public string?   VerifiedRatingColorHex    { get; init; }
    public string?   VerifiedPosition          { get; init; }
    public bool?     VerifiedDatesMatch        { get; init; }
    public string?   Notes                     { get; init; }

    /// <summary>Calculated: true if contacted with verified rating matching declared; false if differing; null if not rated/contacted.</summary>
    public bool?     RatingMatches             { get; init; }

    /// <summary>Calculated: true only if contacted, verified rating exists and differs from declared.</summary>
    public bool      Discrepancy               { get; init; }
}

public sealed record SaveReferenceCheckDto
{
    [Required, StringLength(1)]
    public string OutcomeCode { get; init; } = "P";

    public DateTime? ContactedAt { get; init; }

    [StringLength(1)]
    public string? VerifiedRatingCode { get; init; }

    [MaxLength(200)]
    public string? VerifiedPosition { get; init; }

    public bool? VerifiedDatesMatch { get; init; }

    [MaxLength(4000)]
    public string? Notes { get; init; }
}
