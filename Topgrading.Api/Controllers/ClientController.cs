using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Constants;
using Topgrading.Api.DTOs.Client;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// The companies Assertive recruits for.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class ClientController : ApiControllerBase
{
    private readonly ClientRepo _repo;
    private readonly AuthRepo _auth;

    public ClientController(ClientRepo repo, AuthRepo auth)
    {
        _repo = repo;
        _auth = auth;
    }

    [HttpGet, Authorize(Policy = Perm.CatalogRead)]
    public async Task<ActionResult<IEnumerable<ClientDto>>> List(
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20)
        => Ok(await _repo.ListAsync(page, pageSize));

    [HttpGet("{id:int}"), Authorize(Policy = Perm.CatalogRead)]
    public async Task<ActionResult<ClientDto>> Get(int id)
        => await _repo.GetAsync(id) is { } client
            ? Ok(client)
            : Problem(ErrorCode.NotFound, "Not found");

    [HttpGet("{id:int}/monthly"), Authorize(Policy = Perm.CatalogRead)]
    public async Task<ActionResult<IEnumerable<ClientMonthlyHistoryDto>>> Monthly(
        int id,
        [FromQuery, Range(1, 36)] int months = 12)
        => Ok(await _repo.MonthlyHistoryAsync(id, months));

    [HttpPost, Authorize(Policy = Perm.ClientManage)]
    public async Task<IActionResult> Create([FromBody] ClientCreateDto dto)
    {
        var (result, id) = await _repo.CreateAsync(dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ClientCreated, AuditEntity.Client, id, ClientIp);

        return CreatedAtAction(nameof(Get), new { id }, new { id, message = result.Message });
    }

    [HttpPut("{id:int}"), Authorize(Policy = Perm.ClientManage)]
    public async Task<IActionResult> Update(int id, [FromBody] ClientUpdateDto dto)
    {
        var result = await _repo.UpdateAsync(id, dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ClientUpdated, AuditEntity.Client, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpDelete("{id:int}"), Authorize(Policy = Perm.CatalogManage)]
    public async Task<IActionResult> Deactivate(int id)
    {
        var result = await _repo.DeactivateAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ClientDeactivated, AuditEntity.Client, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpPost("{id:int}/reactivate"), Authorize(Policy = Perm.CatalogManage)]
    public async Task<IActionResult> Reactivate(int id)
    {
        var result = await _repo.ReactivateAsync(id, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ClientReactivated, AuditEntity.Client, id, ClientIp);

        return Ok(new { message = result.Message });
    }
}
