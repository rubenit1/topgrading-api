using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Vacancy;

/// <summary>
/// SalaryMin/SalaryMax/CloseReasonId/CloseReasonName/FinalSalary are commercial data: never
/// returned by anything a candidate or a hiring company can reach (fn_form_my_applications and
/// fn_snapshot select explicit columns and never touch these). This DTO sits only behind
/// VACANCY_READ, which Admin and Recruiter hold and Candidate never does.
/// </summary>
public sealed record VacancyDto
{
    public int      Id                  { get; init; }
    public int      ClientId            { get; init; }
    public string   ClientName          { get; init; } = string.Empty;
    public string   PositionName        { get; init; } = string.Empty;
    /// <summary>Null for a vacancy created from a hand-picked competency list (V022).</summary>
    public short?   PositionTemplateId  { get; init; }
    public string?  TemplateName        { get; init; }
    public int      RecruiterId         { get; init; }
    public string   RecruiterName       { get; init; } = string.Empty;
    public long     CompetencyCount     { get; init; }
    public long     ApplicationCount    { get; init; }
    public bool     Open                { get; init; }
    public bool     Active              { get; init; }
    public DateTime CreatedAt           { get; init; }
    /// <summary>False when the hiring company was retired after this process closed.</summary>
    public bool     ClientActive        { get; init; }
    public decimal  SalaryMin           { get; init; }
    public decimal  SalaryMax           { get; init; }
    public short?   CloseReasonId       { get; init; }
    public string?  CloseReasonName     { get; init; }
    public decimal? FinalSalary         { get; init; }
}

public sealed record VacancyCreateDto : IValidatableObject
{
    [Required, Range(1, int.MaxValue)]
    public int ClientId { get; init; }

    [Required, MaxLength(200)]
    public string PositionName { get; init; } = string.Empty;

    /// <summary>
    /// What the vacancy evaluates, chosen by the recruiter. Same limits as
    /// <see cref="SetVacancyCompetenciesDto"/>: it is the same list, edited later in the detail.
    /// </summary>
    [MaxLength(60)]
    public short[]? CompetencyIds { get; init; }

    /// <summary>
    /// Optional since V022 and no longer offered by the web. Kept so templates can come back as
    /// a starting point: when <see cref="CompetencyIds"/> is absent, the template's competencies
    /// are copied at creation and then diverge.
    /// </summary>
    [Range(1, short.MaxValue)]
    public short? PositionTemplateId { get; init; }

    [Required, Range(1, int.MaxValue)]
    public int RecruiterId { get; init; }

    /// <summary>
    /// Requested up front, like the client or the template, and immutable afterwards. Never
    /// shown to the candidate or the hiring company — see VacancyDto.
    /// </summary>
    [Required, Range(0, 99999999.99)]
    public decimal? SalaryMin { get; init; }

    [Required, Range(0, 99999999.99)]
    public decimal? SalaryMax { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (SalaryMin is not null && SalaryMax is not null && SalaryMax < SalaryMin)
            yield return new ValidationResult(
                "The maximum salary cannot be less than the minimum.",
                [nameof(SalaryMin), nameof(SalaryMax)]);

        if ((CompetencyIds is null || CompetencyIds.Length == 0) && PositionTemplateId is null)
            yield return new ValidationResult(
                "Choose at least one competency.",
                [nameof(CompetencyIds)]);
    }
}

/// <summary>
/// The template is absent on purpose: its competencies were already copied at creation, so
/// changing it afterwards would name one profile while evaluating another.
/// </summary>
public sealed record VacancyUpdateDto
{
    [MaxLength(200)]
    public string? PositionName { get; init; }

    [Range(1, int.MaxValue)]
    public int? RecruiterId { get; init; }
}

/// <summary>
/// Closing (Open = false) takes a close reason; whether it also demands a final salary depends
/// on that reason's catalogue row (requires_salary), which only SQL can look up — the same
/// reasoning that keeps the Diversificado rule out of the education DTO. Reopening (Open = true)
/// ignores both fields and clears them server-side.
/// </summary>
public sealed record VacancyOpenDto
{
    /// <summary>
    /// Nullable on purpose: [Required] cannot detect absence on a non-nullable bool, so an
    /// empty body would bind to false and close the vacancy without anyone asking.
    /// </summary>
    [Required]
    public bool? Open { get; init; }

    public short? CloseReasonId { get; init; }

    [Range(0.01, 99999999.99)]
    public decimal? FinalSalary { get; init; }
}

public sealed record VacancyCompetencyDto
{
    public short  CompetencyId { get; init; }
    public short  Number       { get; init; }
    public string Name         { get; init; } = string.Empty;
    public string CategoryName { get; init; } = string.Empty;
    /// <summary>Already carries a score, so removing it would destroy an evaluation.</summary>
    public bool   Scored       { get; init; }
}

/// <summary>
/// The business refused a cap on how many competencies a vacancy evaluates (the Executive
/// profile alone is 29). The bound here is sanity, not policy: the whole catalogue is ~50, and
/// without it a 256 KB body carries ~60.000 ids that the guards then scan one by one.
/// </summary>
public sealed record SetVacancyCompetenciesDto
{
    [Required, MinLength(1), MaxLength(60)]
    public short[] CompetencyIds { get; init; } = [];
}

public sealed record CultureQuestionDto
{
    public int    Id           { get; init; }
    public string QuestionText { get; init; } = string.Empty;
    public short  SortOrder    { get; init; }
    public bool   Frozen       { get; init; }
}

/// <summary>
/// Three at most — the cap comes from the Snapshot layout. MaxLength on a string[] bounds the
/// array, not its elements, so each question is validated on its own; otherwise a single
/// 200.000-character question is accepted and later rendered in the Snapshot.
/// </summary>
public sealed record SetCultureQuestionsDto : IValidatableObject
{
    [Required, MaxLength(3)]
    public string[] Questions { get; init; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var question in Questions)
        {
            if (string.IsNullOrWhiteSpace(question))
                yield return new ValidationResult("A culture question cannot be empty.",
                                                  [nameof(Questions)]);
            else if (question.Length > 500)
                yield return new ValidationResult("A culture question is limited to 500 characters.",
                                                  [nameof(Questions)]);
        }
    }
}
