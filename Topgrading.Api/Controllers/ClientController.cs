using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.Client;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// The companies Assertive recruits for. They have no access to the system in phase 1 —
/// they only receive the exported Snapshot.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthPolicy.Staff)]
public sealed class ClientController : ApiControllerBase
{
    private readonly ClientRepo _repo;
    private readonly AuthRepo _auth;

    public ClientController(ClientRepo repo, AuthRepo auth)
    {
        _repo = repo;
        _auth = auth;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<ClientDto>>> List(
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20)
        => Ok(await _repo.ListAsync(page, pageSize));

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ClientDto>> Get(int id)
        => await _repo.GetAsync(id) is { } client
            ? Ok(client)
            : Problem(ErrorCode.NotFound, "Not found");

    [HttpGet("{id:int}/monthly")]
    public async Task<ActionResult<IEnumerable<ClientMonthlyHistoryDto>>> Monthly(
        int id,
        [FromQuery, Range(1, 36)] int months = 12)
        => Ok(await _repo.MonthlyHistoryAsync(id, months));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] ClientCreateDto dto)
    {
        var (result, id) = await _repo.CreateAsync(dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ClientCreated, AuditEntity.Client, id, ClientIp);

        return CreatedAtAction(nameof(Get), new { id }, new { id, message = result.Message });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] ClientUpdateDto dto)
    {
        var result = await _repo.UpdateAsync(id, dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ClientUpdated, AuditEntity.Client, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    /// <summary>
    /// AdminOnly and reversible. Refused while the client still has open vacancies, and a
    /// mistake here would otherwise hide every vacancy and candidate under that company.
    /// </summary>
    [HttpDelete("{id:int}"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Deactivate(int id)
    {
        var result = await _repo.DeactivateAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ClientDeactivated, AuditEntity.Client, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpPost("{id:int}/reactivate"), Authorize(Policy = AuthPolicy.AdminOnly)]
    public async Task<IActionResult> Reactivate(int id)
    {
        var result = await _repo.ReactivateAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ClientReactivated, AuditEntity.Client, id, ClientIp);

        return Ok(new { message = result.Message });
    }
}
