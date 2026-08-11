using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.Competency;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// The competency catalogue: one global list, seeded with the 50 Topgrading competencies.
/// The owner maintains it; recruiters read it. Candidates never see it.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthPolicy.Staff)]
public sealed class CompetencyController : ApiControllerBase
{
    private readonly CatalogRepo _catalog;
    private readonly AuthRepo _auth;

    public CompetencyController(CatalogRepo catalog, AuthRepo auth)
    {
        _catalog = catalog;
        _auth    = auth;
    }

    // ---------------------------------------------------------------- reads (Staff)

    [HttpGet]
    public async Task<ActionResult<IEnumerable<CompetencyDto>>> List(
        [FromQuery] bool includeInactive = false)
        => Ok(await _catalog.ListCompetenciesAsync(includeInactive));

    [HttpGet("{id:int}")]
    public async Task<ActionResult<CompetencyDto>> Get(short id)
        => await _catalog.GetCompetencyAsync(id) is { } competency
            ? Ok(competency)
            : Problem(ErrorCode.NotFound, "Not found");

    [HttpGet("{id:int}/questions")]
    public async Task<ActionResult<IEnumerable<CompetencyQuestionDto>>> Questions(short id)
        => Ok(await _catalog.ListQuestionsAsync(id));

    // ---------------------------------------------------------------- writes (Admin)

    [HttpPost, Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Create([FromBody] CompetencyCreateDto dto)
    {
        var (result, id) = await _catalog.CreateCompetencyAsync(dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CompetencyCreated, AuditEntity.Competency, id, ClientIp);

        return CreatedAtAction(nameof(Get), new { id }, new { id, message = result.Message });
    }

    [HttpPut("{id:int}"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Update(short id, [FromBody] CompetencyUpdateDto dto)
    {
        var result = await _catalog.UpdateCompetencyAsync(id, dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CompetencyUpdated, AuditEntity.Competency, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    /// <summary>
    /// Logical retirement. Evaluations already scored against this competency keep resolving;
    /// what disappears is its availability for new templates and vacancies.
    /// </summary>
    [HttpDelete("{id:int}"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Deactivate(short id)
    {
        var result = await _catalog.DeactivateCompetencyAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CompetencyDeactivated, AuditEntity.Competency, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    /// <summary>
    /// Brings a retired competency back. Template membership survived the deactivation, so the
    /// configuration is restored exactly as it was — otherwise a mistaken retirement would
    /// destroy the profile of all three templates with no way back.
    /// </summary>
    [HttpPost("{id:int}/reactivate"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Reactivate(short id)
    {
        var result = await _catalog.ReactivateCompetencyAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CompetencyReactivated, AuditEntity.Competency, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    // ---------------------------------------------------------------- question bank (Admin)

    [HttpPost("{id:int}/questions"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> AddQuestion(short id, [FromBody] CompetencyQuestionCreateDto dto)
    {
        var (result, questionId) = await _catalog.CreateQuestionAsync(id, dto.QuestionText, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.QuestionCreated, AuditEntity.CompetencyQuestion,
            questionId, ClientIp);

        return Created($"/api/competency/{id}/questions", new { id = questionId, message = result.Message });
    }

    [HttpPut("questions/{questionId:int}"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> UpdateQuestion(
        short questionId, [FromBody] CompetencyQuestionUpdateDto dto)
    {
        var result = await _catalog.UpdateQuestionAsync(questionId, dto.QuestionText, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.QuestionUpdated, AuditEntity.CompetencyQuestion,
            questionId, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpDelete("questions/{questionId:int}"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> DeactivateQuestion(short questionId)
    {
        var result = await _catalog.DeactivateQuestionAsync(questionId, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.QuestionDeactivated, AuditEntity.CompetencyQuestion,
            questionId, ClientIp);

        return Ok(new { message = result.Message });
    }
}
