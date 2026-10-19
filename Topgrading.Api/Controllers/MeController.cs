using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.Auth;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;
using Topgrading.Api.Services;

namespace Topgrading.Api.Controllers;

/// <summary>
/// <c>GET /api/auth/me</c>: quién es el usuario y qué puede hacer, según la misma fuente que usa
/// la autorización (<see cref="IPermissionCacheService"/>). La web decide qué pantallas mostrar
/// con esto en vez de con el rol fijo, así que frontend y backend no pueden descuadrarse.
///
/// Vive fuera de <see cref="AuthController"/> a propósito: aquel lleva el presupuesto estrecho
/// de la superficie anónima (login, refresh…) y la web llama a este en cada carga de página.
/// Con ese presupuesto, diez recargas en un minuto dejarían a la persona sin sesión.
/// </summary>
[ApiController]
[Route("api/auth/me")]
[Authorize]
public sealed class MeController : ApiControllerBase
{
    private readonly AuthRepo _auth;
    private readonly IPermissionCacheService _permissions;

    public MeController(AuthRepo auth, IPermissionCacheService permissions)
    {
        _auth        = auth;
        _permissions = permissions;
    }

    /// <summary>
    /// Refleja un cambio de permisos por usuario a lo sumo en el TTL del cache (60 s), y de
    /// inmediato cuando el cambio pasa por <c>PUT /api/user/{id}/permissions</c>, que lo invalida.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<MeResponseDto>> Get()
    {
        // Token válido de una cuenta que ya no existe o fue desactivada: la sesión no vale.
        if (await _auth.GetProfileAsync(CurrentUserId) is not { } profile)
            return Problem(ErrorCode.InvalidCredentials, "Invalid session");

        // PermissionAuthorizationHandler nunca concede un permiso a un CANDIDATE, tenga las
        // filas que tenga. Anunciarle uno sería prometer una pantalla que la API va a rechazar.
        var permissions = profile.RoleCode == RoleCode.Candidate
            ? []
            : await _permissions.GetEffectivePermissionsAsync(CurrentUserId);

        return Ok(new MeResponseDto
        {
            FullName           = profile.FullName,
            Role               = profile.RoleCode,
            MustChangePassword = profile.MustChangePassword,
            Permissions        = permissions.Order(StringComparer.Ordinal).ToList()
        });
    }
}
