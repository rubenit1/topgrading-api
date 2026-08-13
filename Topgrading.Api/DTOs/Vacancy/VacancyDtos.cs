using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Vacancy;

public sealed record VacancyDto
{
    public int      Id                  { get; init; }
    public int      ClientId            { get; init; }
    public string   ClientName          { get; init; } = string.Empty;
    public string   PositionName        { get; init; } = string.Empty;
    public short    PositionTemplateId  { get; init; }
    public string   TemplateName        { get; init; } = string.Empty;
    public int      RecruiterId         { get; init; }
    public string   RecruiterName       { get; init; } = string.Empty;
    public long     CompetencyCount     { get; init; }
    public long     ApplicationCount    { get; init; }
    public bool     Open                { get; init; }
    public bool     Active              { get; init; }
    public DateTime CreatedAt           { get; init; }
    /// <summary>False when the hiring company was retired after this process closed.</summary>
    public bool     ClientActive        { get; init; }
}

public sealed record VacancyCreateDto
{
    [Required, Range(1, int.MaxValue)]
    public int ClientId { get; init; }

    [Required, MaxLength(200)]
    public string PositionName { get; init; } = string.Empty;

    /// <summary>Its competencies are copied into the vacancy at creation and then diverge.</summary>
    [Required, Range(1, short.MaxValue)]
    public short PositionTemplateId { get; init; }

    [Required, Range(1, int.MaxValue)]
    public int RecruiterId { get; init; }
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

public sealed record VacancyOpenDto
{
    /// <summary>
    /// Nullable on purpose: [Required] cannot detect absence on a non-nullable bool, so an
    /// empty body would bind to false and close the vacancy without anyone asking.
    /// </summary>
    [Required]
    public bool? Open { get; init; }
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
