using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Competency;

public sealed record CompetencyDto
{
    public short   Id                { get; init; }
    /// <summary>Topgrading's own 1–50 numbering, the identifier Assertive already uses.</summary>
    public short   Number            { get; init; }
    public string  Name              { get; init; } = string.Empty;
    public string  Definition        { get; init; } = string.Empty;
    public string  CategoryName      { get; init; } = string.Empty;
    public string? TrainabilityCode  { get; init; }
    public string? TrainabilityName  { get; init; }
    /// <summary>Derived, never stored: shows which competencies still lack their question set.</summary>
    public long    QuestionCount     { get; init; }
    public bool    Active            { get; init; }
}

public sealed record CompetencyCreateDto
{
    [Required, Range(1, 999)]
    public short Number { get; init; }

    [Required, MaxLength(120)]
    public string Name { get; init; } = string.Empty;

    [Required, MaxLength(4000)]
    public string Definition { get; init; } = string.Empty;

    [Required, MaxLength(50)]
    public string CategoryName { get; init; } = string.Empty;

    /// <summary>EASY / FEASIBLE / HARD. Optional: three of the fifty have none in the source.</summary>
    [MaxLength(20)]
    public string? TrainabilityCode { get; init; }
}

public sealed record CompetencyUpdateDto
{
    [Range(1, 999)]
    public short? Number { get; init; }

    [MaxLength(120)]
    public string? Name { get; init; }

    [MaxLength(4000)]
    public string? Definition { get; init; }

    [MaxLength(50)]
    public string? CategoryName { get; init; }

    [MaxLength(20)]
    public string? TrainabilityCode { get; init; }
}

public sealed record CompetencyQuestionDto
{
    public short  Id            { get; init; }
    public short  CompetencyId  { get; init; }
    public string QuestionText  { get; init; } = string.Empty;
    public short  SortOrder     { get; init; }
    public bool   Active        { get; init; }
}

public sealed record CompetencyQuestionCreateDto
{
    [Required, MaxLength(2000)]
    public string QuestionText { get; init; } = string.Empty;
}

public sealed record CompetencyQuestionUpdateDto
{
    [Required, MaxLength(2000)]
    public string QuestionText { get; init; } = string.Empty;
}
