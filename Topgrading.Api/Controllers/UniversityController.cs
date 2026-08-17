using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.University;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// The university catalogue: higher education institutions in Guatemala.
/// Read is available to all authenticated users (Staff and Candidates).
/// Mutations are restricted to administrators.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class UniversityController : ApiControllerBase
{
    private readonly CatalogRepo _catalog;
    private readonly AuthRepo _auth;

    public UniversityController(CatalogRepo catalog, AuthRepo auth)
    {
        _catalog = catalog;
        _auth    = auth;
    }

    // ---------------------------------------------------------------- reads (Staff + Candidate)

    // Deactivated universities are an admin's view of the catalogue. Both reads apply the same
    // rule: asking by id must not reveal what the listing hides.
    private bool AllowInactive(bool requested) => requested && User.IsInRole(RoleCode.Admin);

    [HttpGet]
    public async Task<ActionResult<IEnumerable<UniversityDto>>> List([FromQuery] bool includeInactive = false)
        => Ok(await _catalog.ListUniversitiesAsync(AllowInactive(includeInactive)));

    [HttpGet("{id:int}")]
    public async Task<ActionResult<UniversityDto>> Get(short id, [FromQuery] bool includeInactive = false)
        => await _catalog.GetUniversityAsync(id, AllowInactive(includeInactive)) is { } university
            ? Ok(university)
            : Problem(ErrorCode.NotFound, "University not found");

    // ---------------------------------------------------------------- writes (AdminOnly)

    [HttpPost, Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Create([FromBody] UniversityCreateDto dto)
    {
        var (result, id) = await _catalog.CreateUniversityAsync(dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.UniversityCreated, AuditEntity.University, id, ClientIp);

        return CreatedAtAction(nameof(Get), new { id }, new { id, message = result.Message });
    }

    [HttpPut("{id:int}"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Update(short id, [FromBody] UniversityUpdateDto dto)
    {
        var result = await _catalog.UpdateUniversityAsync(id, dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.UniversityUpdated, AuditEntity.University, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpDelete("{id:int}"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Deactivate(short id)
    {
        var result = await _catalog.DeactivateUniversityAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.UniversityDeactivated, AuditEntity.University, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpPost("{id:int}/reactivate"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Reactivate(short id)
    {
        var result = await _catalog.ReactivateUniversityAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.UniversityReactivated, AuditEntity.University, id, ClientIp);

        return Ok(new { message = result.Message });
    }
}
