using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Constants;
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
[Authorize]
public sealed class VacancyController : ApiControllerBase
{
    private readonly VacancyRepo _repo;
    private readonly AuthRepo _auth;

    public VacancyController(VacancyRepo repo, AuthRepo auth)
    {
        _repo = repo;
        _auth = auth;
    }

    [HttpGet, Authorize(Policy = Perm.VacancyRead)]
    public async Task<ActionResult<IEnumerable<VacancyDto>>> List(
        [FromQuery] int? clientId, [FromQuery] int? recruiterId,
        [FromQuery] bool? open = null,
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20)
        => Ok(await _repo.ListVacanciesAsync(clientId, recruiterId, open, page, pageSize));

    [HttpGet("{id:int}"), Authorize(Policy = Perm.VacancyRead)]
    public async Task<ActionResult<VacancyDto>> Get(int id)
        => await _repo.GetVacancyAsync(id) is { } vacancy
            ? Ok(vacancy)
            : Problem(ErrorCode.NotFound, "Not found");

    [HttpPost, Authorize(Policy = Perm.VacancyCreate)]
    public async Task<IActionResult> Create([FromBody] VacancyCreateDto dto)
    {
        var (result, id) = await _repo.CreateVacancyAsync(dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.VacancyCreated, AuditEntity.Vacancy, id, ClientIp);

        return CreatedAtAction(nameof(Get), new { id }, new { id, message = result.Message });
    }

    [HttpPut("{id:int}"), Authorize(Policy = Perm.VacancyUpdate)]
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
    [HttpPut("{id:int}/open"), Authorize(Policy = Perm.VacancyUpdate)]
    public async Task<IActionResult> SetOpen(int id, [FromBody] VacancyOpenDto dto)
    {
        var result = await _repo.SetVacancyOpenAsync(
            id, dto.Open!.Value, CurrentUserId, dto.CloseReasonId, dto.FinalSalary);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId,
            dto.Open!.Value ? AuditAction.VacancyReopened : AuditAction.VacancyClosed,
            AuditEntity.Vacancy, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    /// <summary>Deleting a vacancy is a high-privilege action.</summary>
    [HttpDelete("{id:int}"), Authorize(Policy = Perm.VacancyDelete)]
    public async Task<IActionResult> Deactivate(int id)
    {
        var result = await _repo.DeactivateVacancyAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.VacancyDeactivated, AuditEntity.Vacancy, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    // ---------------------------------------------------------------- what it evaluates

    [HttpGet("{id:int}/competencies"), Authorize(Policy = Perm.VacancyRead)]
    public async Task<ActionResult<IEnumerable<VacancyCompetencyDto>>> Competencies(int id)
        => Ok(await _repo.ListVacancyCompetenciesAsync(id));

    /// <summary>
    /// Replaces the set. A competency that already carries a score cannot be dropped — that
    /// would silently delete an evaluation the recruiter recorded.
    /// </summary>
    [HttpPut("{id:int}/competencies"), Authorize(Policy = Perm.VacancyUpdate)]
    public async Task<IActionResult> SetCompetencies(
        int id, [FromBody] SetVacancyCompetenciesDto dto)
    {
        var result = await _repo.SetVacancyCompetenciesAsync(id, dto.CompetencyIds, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.VacancyCompetenciesSet, AuditEntity.Vacancy, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpGet("{id:int}/culturequestions"), Authorize(Policy = Perm.VacancyRead)]
    public async Task<ActionResult<IEnumerable<CultureQuestionDto>>> CultureQuestions(int id)
        => Ok(await _repo.ListCultureQuestionsAsync(id));

    /// <summary>Up to three, and frozen once a candidate has answered them.</summary>
    [HttpPut("{id:int}/culturequestions"), Authorize(Policy = Perm.VacancyUpdate)]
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
