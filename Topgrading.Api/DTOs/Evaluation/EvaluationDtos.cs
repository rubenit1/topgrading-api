using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Evaluation;

/// <summary>One job with the findings the recruiter recorded against it during the CIDS.</summary>
public sealed record InterviewDto
{
    public int     JobId                { get; init; }
    public short   SortOrder            { get; init; }
    public string  CompanyName          { get; init; } = string.Empty;
    public string  PositionName         { get; init; } = string.Empty;
    public string  SupervisorName       { get; init; } = string.Empty;
    /// <summary>What the candidate declared. The recruiter may find a different one.</summary>
    public string  DeclaredReasonCode   { get; init; } = string.Empty;
    public string? Successes            { get; init; }
    public string? Failures             { get; init; }
    public string? SupervisorStrengths  { get; init; }
    public string? SupervisorWeaknesses { get; init; }
    public string? OverallPerformance   { get; init; }
    public string? RealLeavingReason    { get; init; }
}

public sealed record SaveInterviewDto
{
    [MaxLength(4000)] public string? Successes            { get; init; }
    [MaxLength(4000)] public string? Failures             { get; init; }
    [MaxLength(4000)] public string? SupervisorStrengths  { get; init; }
    [MaxLength(4000)] public string? SupervisorWeaknesses { get; init; }
    [MaxLength(4000)] public string? OverallPerformance   { get; init; }

    /// <summary>The reason the interview uncovered, which may differ from the declared one.</summary>
    [MaxLength(4000)] public string? RealLeavingReason { get; init; }
}

public sealed record CompetencyScoreDto
{
    public short   CompetencyId  { get; init; }
    public short   Number        { get; init; }
    public string  Name          { get; init; } = string.Empty;
    public string  Definition    { get; init; } = string.Empty;
    public string  CategoryName  { get; init; } = string.Empty;
    /// <summary>Null while unscored, so the form shows the whole list from the start.</summary>
    public short?  Score         { get; init; }
    public long    QuestionCount { get; init; }
}

public sealed record ScoreEntryDto
{
    [Required, Range(1, short.MaxValue)]
    public short CompetencyId { get; init; }

    [Required, Range(1, 5)]
    public short? Score { get; init; }
}

public sealed record SetScoresDto
{
    /// <summary>
    /// No upper bound on how many: the Executive profile alone evaluates 29, and the business
    /// refused a cap. The bound here is sanity, matching the size of the catalogue.
    /// </summary>
    [Required, MinLength(1), MaxLength(60)]
    public ScoreEntryDto[] Scores { get; init; } = [];
}

public sealed record CompetencyAnswerDto
{
    public short   QuestionId   { get; init; }
    public short   CompetencyId { get; init; }
    public string  Competency   { get; init; } = string.Empty;
    public string  QuestionText { get; init; } = string.Empty;
    public short   SortOrder    { get; init; }
    public string? AnswerText   { get; init; }
}

public sealed record AnswerEntryDto
{
    [Required, Range(1, short.MaxValue)]
    public short QuestionId { get; init; }

    [Required, MaxLength(4000)]
    public string AnswerText { get; init; } = string.Empty;
}

public sealed record SetAnswersDto
{
    [Required, MinLength(1), MaxLength(200)]
    public AnswerEntryDto[] Answers { get; init; } = [];
}

public sealed record CultureAnswerDto
{
    public int     QuestionId   { get; init; }
    public string  QuestionText { get; init; } = string.Empty;
    public short   SortOrder    { get; init; }
    public string? AnswerText   { get; init; }
}

public sealed record CultureAnswerEntryDto
{
    [Required, Range(1, int.MaxValue)]
    public int QuestionId { get; init; }

    [Required, MaxLength(4000)]
    public string AnswerText { get; init; } = string.Empty;
}

public sealed record SetCultureAnswersDto
{
    [Required, MinLength(1), MaxLength(3)]
    public CultureAnswerEntryDto[] Answers { get; init; } = [];
}

public sealed record SaveExamDto
{
    /// <summary>Nullable so the mark can be cleared; the range is enforced either way.</summary>
    [Range(0, 100)]
    public short? ExamScore { get; init; }
}

/// <summary>
/// Closing the process. The reason is mandatory because the platform never labels anyone
/// A/B/C — this written judgement is the only record of why the decision went that way.
/// </summary>
public sealed record DecideDto
{
    [Required]
    public bool? Accepted { get; init; }

    [Required, MinLength(10), MaxLength(4000)]
    public string Reason { get; init; } = string.Empty;
}

/// <summary>
/// Headline numbers for the recruiter's screen. The average is a guide, never a verdict.
/// </summary>
public sealed record EvaluationSummaryDto
{
    public long      CompetencyTotal    { get; init; }
    public long      CompetencyScored   { get; init; }
    public decimal?  CompetencyAverage  { get; init; }
    public short?    ExamScore          { get; init; }
    public string?   DecisionReason     { get; init; }
    public DateTime? DecidedAt          { get; init; }
    public string?   DecidedByName      { get; init; }
    public string    StatusCode         { get; init; } = string.Empty;
    /// <summary>False before the candidate submits and once the decision is closed.</summary>
    public bool      Editable           { get; init; }
}
