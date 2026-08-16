using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.Vacancy;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// Vacancies. Creating one copies the chosen template's competencies; from then on the two are
/// independent, so editing a template never rewrites an evaluation already under way.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthPolicy.Staff)]
public sealed class VacancyController : ApiControllerBase
{
    private readonly VacancyRepo _repo;
    private readonly AuthRepo _auth;

    public VacancyController(VacancyRepo repo, AuthRepo auth)
    {
        _repo = repo;
        _auth = auth;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<VacancyDto>>> List(
        [FromQuery] int? clientId, [FromQuery] int? recruiterId,
        // Se llama `open` y no `onlyOpen` porque es lo que el frontend manda desde siempre. Mientras
        // el nombre no coincidió, ASP.NET descartó el parámetro sin decir nada y toda la lista salía
        // sin filtrar: las tres pestañas mostraban lo mismo. Un parámetro de consulta que no liga no
        // rompe nada, y por eso hay que probarlo.
        [FromQuery] bool? open = null,
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20)
        => Ok(await _repo.ListVacanciesAsync(clientId, recruiterId, open, page, pageSize));

    [HttpGet("{id:int}")]
    public async Task<ActionResult<VacancyDto>> Get(int id)
        => await _repo.GetVacancyAsync(id) is { } vacancy
            ? Ok(vacancy)
            : Problem(ErrorCode.NotFound, "Not found");

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] VacancyCreateDto dto)
    {
        var (result, id) = await _repo.CreateVacancyAsync(dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.VacancyCreated, AuditEntity.Vacancy, id, ClientIp);

        return CreatedAtAction(nameof(Get), new { id }, new { id, message = result.Message });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] VacancyUpdateDto dto)
    {
        var result = await _repo.UpdateVacancyAsync(id, dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.VacancyUpdated, AuditEntity.Vacancy, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    /// <summary>
    /// Closing is the normal end of a process and keeps everything readable. Deactivating is
    /// only for a vacancy created by mistake, and the function refuses it once applications exist.
    /// </summary>
    [HttpPut("{id:int}/open")]
    public async Task<IActionResult> SetOpen(int id, [FromBody] VacancyOpenDto dto)
    {
        var result = await _repo.SetVacancyOpenAsync(id, dto.Open!.Value, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId,
            dto.Open!.Value ? AuditAction.VacancyReopened : AuditAction.VacancyClosed,
            AuditEntity.Vacancy, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    /// <summary>AdminOnly: closing is the reversible end of a process, this is not.</summary>
    [HttpDelete("{id:int}"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Deactivate(int id)
    {
        var result = await _repo.DeactivateVacancyAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.VacancyDeactivated, AuditEntity.Vacancy, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    // ---------------------------------------------------------------- what it evaluates

    [HttpGet("{id:int}/competencies")]
    public async Task<ActionResult<IEnumerable<VacancyCompetencyDto>>> Competencies(int id)
        => Ok(await _repo.ListVacancyCompetenciesAsync(id));

    /// <summary>
    /// Replaces the set. A competency that already carries a score cannot be dropped — that
    /// would silently delete an evaluation the recruiter recorded.
    /// </summary>
    [HttpPut("{id:int}/competencies")]
    public async Task<IActionResult> SetCompetencies(
        int id, [FromBody] SetVacancyCompetenciesDto dto)
    {
        var result = await _repo.SetVacancyCompetenciesAsync(id, dto.CompetencyIds, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.VacancyCompetenciesSet, AuditEntity.Vacancy, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpGet("{id:int}/culturequestions")]
    public async Task<ActionResult<IEnumerable<CultureQuestionDto>>> CultureQuestions(int id)
        => Ok(await _repo.ListCultureQuestionsAsync(id));

    /// <summary>Up to three, and frozen once a candidate has answered them.</summary>
    [HttpPut("{id:int}/culturequestions")]
    public async Task<IActionResult> SetCultureQuestions(
        int id, [FromBody] SetCultureQuestionsDto dto)
    {
        var result = await _repo.SetCultureQuestionsAsync(id, dto.Questions, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.VacancyCultureQuestionsSet, AuditEntity.Vacancy, id, ClientIp);

        return Ok(new { message = result.Message });
    }
}
