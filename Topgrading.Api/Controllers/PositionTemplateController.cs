using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.PositionTemplate;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// The three position templates that preload competencies into a vacancy. They are fixed
/// business categories, so there is no create or delete — only renaming and setting their
/// competency list.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthPolicy.Staff)]
public sealed class PositionTemplateController : ApiControllerBase
{
    private readonly CatalogRepo _catalog;
    private readonly AuthRepo _auth;

    public PositionTemplateController(CatalogRepo catalog, AuthRepo auth)
    {
        _catalog = catalog;
        _auth    = auth;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<PositionTemplateDto>>> List()
        => Ok(await _catalog.ListTemplatesAsync());

    [HttpGet("{id:int}")]
    public async Task<ActionResult<PositionTemplateDto>> Get(short id)
        => await _catalog.GetTemplateAsync(id) is { } template
            ? Ok(template)
            : Problem(ErrorCode.NotFound, "Not found");

    [HttpGet("{id:int}/competencies")]
    public async Task<ActionResult<IEnumerable<TemplateCompetencyDto>>> Competencies(short id)
        => Ok(await _catalog.ListTemplateCompetenciesAsync(id));

    [HttpPut("{id:int}"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Rename(short id, [FromBody] PositionTemplateUpdateDto dto)
    {
        var result = await _catalog.RenameTemplateAsync(id, dto.Name, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.TemplateUpdated, AuditEntity.PositionTemplate, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    /// <summary>
    /// Replaces the whole set. Vacancies created earlier keep the competencies they copied —
    /// changing a template must never rewrite an evaluation already under way.
    /// </summary>
    [HttpPut("{id:int}/competencies"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> SetCompetencies(
        short id, [FromBody] SetTemplateCompetenciesDto dto)
    {
        var result = await _catalog.SetTemplateCompetenciesAsync(id, dto.CompetencyIds, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.TemplateCompetenciesSet,
            AuditEntity.PositionTemplate, id, ClientIp);

        return Ok(new { message = result.Message });
    }
}
