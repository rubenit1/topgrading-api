using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Application;

public sealed record ApplicationDto
{
    public int       Id             { get; init; }
    public int       CandidateId    { get; init; }
    public string    CandidateName  { get; init; } = string.Empty;
    public string    NationalId     { get; init; } = string.Empty;
    public int       VacancyId      { get; init; }
    public string    PositionName   { get; init; } = string.Empty;
    public string    ClientName     { get; init; } = string.Empty;
    public string    StatusCode     { get; init; } = string.Empty;
    public string    StatusName     { get; init; } = string.Empty;
    /// <summary>Set at submit. Non-null means the candidate can no longer write.</summary>
    public DateTime? SubmittedAt    { get; init; }
    public long      FlagCount      { get; init; }
    public DateTime  CreatedAt      { get; init; }
    public long      TotalCount     { get; init; }
    public bool      VacancyOpen    { get; init; }
}

public sealed record ChangeApplicationStatusDto
{
    /// <summary>
    /// INVITED, FILLING and COMPLETED are driven by the candidate's own progress and are
    /// refused here; the recruiter moves the process from INTERVIEWING onwards.
    /// </summary>
    [Required, RegularExpression("^(INTERVIEWING|EVALUATED|PRESENTED|ACCEPTED|REJECTED)$")]
    public string StatusCode { get; init; } = string.Empty;
}
