using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.PositionTemplate;

public sealed record PositionTemplateDto
{
    public short  Id               { get; init; }
    public string TemplateCode     { get; init; } = string.Empty;
    public string Name             { get; init; } = string.Empty;
    public long   CompetencyCount  { get; init; }
    public bool   Active           { get; init; }
}

public sealed record PositionTemplateUpdateDto
{
    [Required, MaxLength(80)]
    public string Name { get; init; } = string.Empty;
}

public sealed record TemplateCompetencyDto
{
    public short  CompetencyId  { get; init; }
    public short  Number        { get; init; }
    public string Name          { get; init; } = string.Empty;
    public string CategoryName  { get; init; } = string.Empty;
    public bool   Active        { get; init; }
}

/// <summary>
/// The whole set is replaced at once. A per-item add/remove API would let a half-finished edit
/// leave the template in a state nobody chose.
/// </summary>
public sealed record SetTemplateCompetenciesDto
{
    /// <summary>
    /// [Required] alone would not catch an empty array — it only rejects null — and an empty
    /// list would silently leave a template that preloads nothing into every future vacancy.
    /// The upper bound tracks the size of the catalogue.
    /// </summary>
    [Required, MinLength(1), MaxLength(60)]
    public short[] CompetencyIds { get; init; } = [];
}

public sealed record CatalogItemDto
{
    public string  Code       { get; init; } = string.Empty;
    public string  Name       { get; init; } = string.Empty;
    public string? Extra      { get; init; }
    public short?  SortOrder  { get; init; }
}

public sealed record EducationStatusDto
{
    public short  Id         { get; init; }
    public string Name       { get; init; } = string.Empty;
    public bool   NeedsTerm  { get; init; }
    public short  SortOrder  { get; init; }
    public bool   Active     { get; init; }
}

public sealed record EducationLevelStatusDto
{
    public short  EducationLevelId   { get; init; }
    public short  EducationStatusId  { get; init; }
    public string StatusName         { get; init; } = string.Empty;
    public bool   NeedsTerm          { get; init; }
    public short  SortOrder          { get; init; }
}
