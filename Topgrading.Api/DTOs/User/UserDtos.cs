using System.ComponentModel.DataAnnotations;

namespace Topgrading.Api.DTOs.User;

public sealed record UserDto
{
    public int       Id                 { get; init; }
    public string    FullName           { get; init; } = string.Empty;
    public string    Email              { get; init; } = string.Empty;
    public string    RoleCode           { get; init; } = string.Empty;
    public bool      MustChangePassword { get; init; }
    public bool      Active             { get; init; }
    public DateTime? LastLoginAt        { get; init; }
    public DateTime  CreatedAt          { get; init; }
}

/// <summary>
/// Una reclutadora para asignarle una vacante. Sólo id y nombre: el resto del expediente de una
/// cuenta interna —correo, último ingreso, si debe cambiar contraseña— es de administración, y
/// asignar un proceso no requiere verlo.
/// </summary>
public sealed record StaffOptionDto
{
    public int    Id       { get; init; }
    public string FullName { get; init; } = string.Empty;
}

public sealed record UserCreateDto
{
    [Required, MaxLength(200)]
    public string FullName { get; init; } = string.Empty;

    [Required, EmailAddress, MaxLength(254)]
    public string Email { get; init; } = string.Empty;

    /// <summary>ADMIN or RECRUITER. Candidates are created through the candidate flow.</summary>
    [Required, RegularExpression("^(ADMIN|RECRUITER)$")]
    public string RoleCode { get; init; } = string.Empty;
}

public sealed record UserUpdateDto
{
    [Required, MaxLength(200)]
    public string FullName { get; init; } = string.Empty;

    [Required, EmailAddress, MaxLength(254)]
    public string Email { get; init; } = string.Empty;

    /// <summary>
    /// Optional: null leaves the role untouched. Making it required would force the caller to
    /// send a staff role when only fixing a candidate's name, silently promoting the account.
    /// </summary>
    [RegularExpression("^(ADMIN|RECRUITER)$")]
    public string? RoleCode { get; init; }
}
