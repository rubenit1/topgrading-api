using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.University;

public sealed record UniversityDto
{
    public short  Id     { get; init; }
    public string Name   { get; init; } = string.Empty;
    public bool   Active { get; init; }
}

public sealed record UniversityCreateDto
{
    [Required(ErrorMessage = "University name is required."), MaxLength(120, ErrorMessage = "University name cannot exceed 120 characters.")]
    public string Name { get; init; } = string.Empty;

    public UniversityCreateDto() { }
    public UniversityCreateDto(string name) => Name = name;
}

public sealed record UniversityUpdateDto
{
    [Required(ErrorMessage = "University name is required."), MaxLength(120, ErrorMessage = "University name cannot exceed 120 characters.")]
    public string Name { get; init; } = string.Empty;

    public UniversityUpdateDto() { }
    public UniversityUpdateDto(string name) => Name = name;
}
