using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.Client;

public sealed record ClientDto
{
    public int      Id            { get; init; }
    public string   Name          { get; init; } = string.Empty;
    public string?  ContactName   { get; init; }
    public string?  ContactPhone1 { get; init; }
    public string?  ContactPhone2 { get; init; }
    public string?  Email         { get; init; }
    public string?  Nit           { get; init; }
    public long     VacancyCount  { get; init; }
    public long     OpenCount     { get; init; }
    public bool     Active        { get; init; }
    public DateTime CreatedAt     { get; init; }
    public long     TotalCount    { get; init; }
}

public sealed record ClientCreateDto
{
    [Required, MaxLength(200)]
    public string Name { get; init; } = string.Empty;

    [MaxLength(200)]
    public string? ContactName { get; init; }

    [MaxLength(20)]
    public string? ContactPhone1 { get; init; }

    [MaxLength(20)]
    public string? ContactPhone2 { get; init; }

    [EmailAddress, MaxLength(254)]
    public string? Email { get; init; }

    [MaxLength(15), RegularExpression(@"^[0-9]+(-?[0-9Kk])?$", ErrorMessage = "Formato de NIT inválido.")]
    public string? Nit { get; init; }
}

public sealed record ClientUpdateDto
{
    [Required, MaxLength(200)]
    public string Name { get; init; } = string.Empty;

    [MaxLength(200)]
    public string? ContactName { get; init; }

    [MaxLength(20)]
    public string? ContactPhone1 { get; init; }

    [MaxLength(20)]
    public string? ContactPhone2 { get; init; }

    [EmailAddress, MaxLength(254)]
    public string? Email { get; init; }

    [MaxLength(15), RegularExpression(@"^[0-9]+(-?[0-9Kk])?$", ErrorMessage = "Formato de NIT inválido.")]
    public string? Nit { get; init; }
}

public sealed record ClientMonthlyHistoryDto
{
    public DateOnly Month          { get; init; }
    public long     CandidateCount { get; init; }
    public long     VacancyCount   { get; init; }
    public long     HiredCount     { get; init; }
}
