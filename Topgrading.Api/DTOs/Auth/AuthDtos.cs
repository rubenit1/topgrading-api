using System.ComponentModel.DataAnnotations;
using Topgrading.Api.Services;

namespace Topgrading.Api.DTOs.Auth;

public sealed record LoginRequestDto
{
    [Required, EmailAddress, MaxLength(254)]
    public string Email { get; init; } = string.Empty;

    [Required, MaxLength(128)]
    public string Password { get; init; } = string.Empty;
}

/// <summary>The refresh token is absent on purpose: it travels only as an HttpOnly cookie.</summary>
public sealed record LoginResponseDto
{
    public string AccessToken          { get; init; } = string.Empty;
    public int    ExpiresInSeconds     { get; init; }
    public string FullName             { get; init; } = string.Empty;
    public string Role                 { get; init; } = string.Empty;
    public bool   MustChangePassword   { get; init; }
}

public sealed record ChangePasswordDto
{
    [Required, MaxLength(128)]
    public string CurrentPassword { get; init; } = string.Empty;

    [Required, MinLength(PasswordService.MinimumPasswordLength), MaxLength(128)]
    public string NewPassword { get; init; } = string.Empty;
}

public sealed record ForgotPasswordDto
{
    [Required, EmailAddress, MaxLength(254)]
    public string Email { get; init; } = string.Empty;
}

public sealed record ResetPasswordDto
{
    [Required, MaxLength(200)]
    public string Token { get; init; } = string.Empty;

    [Required, MinLength(PasswordService.MinimumPasswordLength), MaxLength(128)]
    public string NewPassword { get; init; } = string.Empty;
}

/// <summary>
/// Respuesta de <c>GET /api/auth/me</c>: lo que la web necesita para decidir qué mostrar.
/// <see cref="Permissions"/> son los permisos efectivos (rol + excepciones por usuario), los
/// mismos que evalúa la API, ordenados alfabéticamente. Sin datos sensibles a propósito.
/// </summary>
public sealed record MeResponseDto
{
    public string                FullName           { get; init; } = string.Empty;
    public string                Role               { get; init; } = string.Empty;
    public bool                  MustChangePassword { get; init; }
    public IReadOnlyList<string> Permissions        { get; init; } = [];
}
