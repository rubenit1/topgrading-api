using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Constants;
using Topgrading.Api.DTOs.Application;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// Applications — a candidate's participation in one vacancy. Everything the candidate fills in
/// and everything the recruiter evaluates hangs from here, never from the person.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class ApplicationController : ApiControllerBase
{
    private readonly ApplicationRepo _repo;
    private readonly AuthRepo _auth;

    public ApplicationController(ApplicationRepo repo, AuthRepo auth)
    {
        _repo = repo;
        _auth = auth;
    }

    [HttpGet, Authorize(Policy = Perm.ApplicationRead)]
    public async Task<ActionResult<IEnumerable<ApplicationDto>>> List(
        [FromQuery] int? candidateId, [FromQuery] int? vacancyId, [FromQuery] string? statusCode,
        [FromQuery] int? recruiterId, [FromQuery] bool? submitted,
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20)
        => Ok(await _repo.ListApplicationsAsync(candidateId, vacancyId, statusCode, recruiterId, submitted, page, pageSize));

    [HttpGet("{id:int}"), Authorize(Policy = Perm.ApplicationRead)]
    public async Task<ActionResult<ApplicationDto>> Get(int id)
    {
        if (await _repo.GetApplicationAsync(id) is not { } application)
            return Problem(ErrorCode.NotFound, "Not found");

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ApplicationViewed, AuditEntity.Application, id, ClientIp);

        return Ok(application);
    }

    /// <summary>
    /// Moves the process forward. The early states belong to the candidate's own progress and
    /// are refused here — a COMPLETED application set by hand would have no submission behind it.
    /// </summary>
    [HttpPut("{id:int}/status"), Authorize(Policy = Perm.ApplicationStageUpdate)]
    public async Task<IActionResult> ChangeStatus(
        int id, [FromBody] ChangeApplicationStatusDto dto)
    {
        var result = await _repo.ChangeStatusAsync(id, dto.StatusCode, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ApplicationStatusChanged,
            AuditEntity.Application, id, ClientIp);

        return Ok(new { message = result.Message });
    }
}
