using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Client;

public sealed record ClientDto
{
    public int      Id            { get; init; }
    public string   Name          { get; init; } = string.Empty;
    public long     VacancyCount  { get; init; }
    public long     OpenCount     { get; init; }
    public bool     Active        { get; init; }
    public DateTime CreatedAt     { get; init; }
}

public sealed record ClientCreateDto
{
    [Required, MaxLength(200)]
    public string Name { get; init; } = string.Empty;
}

public sealed record ClientUpdateDto
{
    [Required, MaxLength(200)]
    public string Name { get; init; } = string.Empty;
}
