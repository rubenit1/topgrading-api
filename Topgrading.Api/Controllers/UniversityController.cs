using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Constants;
using Topgrading.Api.DTOs.University;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// The university catalogue: higher education institutions in Guatemala.
/// Read is available to all authenticated users (Staff and Candidates): the candidate's own
/// education step lists them, and no permission represents "any signed-in person".
/// Mutations need CATALOG_MANAGE, which by role is exactly ADMIN — the same people the former
/// AdminOnly policy let through, but now adjustable per user like every other catalogue.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class UniversityController : ApiControllerBase
{
    private readonly CatalogRepo _catalog;
    private readonly AuthRepo _auth;
    private readonly IAuthorizationService _authorization;

    public UniversityController(CatalogRepo catalog, AuthRepo auth, IAuthorizationService authorization)
    {
        _catalog       = catalog;
        _auth          = auth;
        _authorization = authorization;
    }

    // ---------------------------------------------------------------- reads (Staff + Candidate)

    // Deactivated universities are the view of whoever administers the catalogue. Both reads
    // apply the same rule: asking by id must not reveal what the listing hides. It goes through
    // the same policy as the writes (not a role check) so a per-user grant or revocation of
    // CATALOG_MANAGE moves both together.
    private async Task<bool> AllowInactiveAsync(bool requested) =>
        requested && (await _authorization.AuthorizeAsync(User, Perm.CatalogManage)).Succeeded;

    [HttpGet]
    public async Task<ActionResult<IEnumerable<UniversityDto>>> List([FromQuery] bool includeInactive = false)
        => Ok(await _catalog.ListUniversitiesAsync(await AllowInactiveAsync(includeInactive)));

    [HttpGet("{id:int}")]
    public async Task<ActionResult<UniversityDto>> Get(short id, [FromQuery] bool includeInactive = false)
        => await _catalog.GetUniversityAsync(id, await AllowInactiveAsync(includeInactive)) is { } university
            ? Ok(university)
            : Problem(ErrorCode.NotFound, "University not found");

    // ---------------------------------------------------------------- writes (CATALOG_MANAGE)

    [HttpPost, Authorize(Policy = Perm.CatalogManage)]
    public async Task<IActionResult> Create([FromBody] UniversityCreateDto dto)
    {
        var (result, id) = await _catalog.CreateUniversityAsync(dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.UniversityCreated, AuditEntity.University, id, ClientIp);

        return CreatedAtAction(nameof(Get), new { id }, new { id, message = result.Message });
    }

    [HttpPut("{id:int}"), Authorize(Policy = Perm.CatalogManage)]
    public async Task<IActionResult> Update(short id, [FromBody] UniversityUpdateDto dto)
    {
        var result = await _catalog.UpdateUniversityAsync(id, dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.UniversityUpdated, AuditEntity.University, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpDelete("{id:int}"), Authorize(Policy = Perm.CatalogManage)]
    public async Task<IActionResult> Deactivate(short id)
    {
        var result = await _catalog.DeactivateUniversityAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.UniversityDeactivated, AuditEntity.University, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpPost("{id:int}/reactivate"), Authorize(Policy = Perm.CatalogManage)]
    public async Task<IActionResult> Reactivate(short id)
    {
        var result = await _catalog.ReactivateUniversityAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.UniversityReactivated, AuditEntity.University, id, ClientIp);

        return Ok(new { message = result.Message });
    }
}
