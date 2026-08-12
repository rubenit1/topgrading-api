using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.Dashboard;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// What the recruiter sees on opening the platform: how much work is waiting, where each process
/// is, and which histories came back with something worth asking about.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthPolicy.Staff)]
public sealed class DashboardController : ApiControllerBase
{
    private readonly DashboardRepo _repo;

    public DashboardController(DashboardRepo repo) => _repo = repo;

    [HttpGet]
    public async Task<ActionResult<DashboardIndicatorsDto>> Indicators()
        => Ok(await _repo.IndicatorsAsync());

    [HttpGet("pipeline")]
    public async Task<ActionResult<IEnumerable<PipelineStageDto>>> Pipeline()
        => Ok(await _repo.PipelineAsync());

    [HttpGet("flagged")]
    public async Task<ActionResult<IEnumerable<FlaggedApplicationDto>>> Flagged(
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20)
        => Ok(await _repo.FlaggedAsync(page, pageSize));
}
