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

    /// <summary>
    /// Far beyond any real list, and short of the overflow: `int.MaxValue` multiplied by the page
    /// size overflows the offset inside the function, which answers a 500 with no error code
    /// instead of an empty page.
    /// </summary>
    private const int MaxPage = 100_000;

    public DashboardController(DashboardRepo repo) => _repo = repo;

    [HttpGet]
    public async Task<ActionResult<DashboardIndicatorsDto>> Indicators([FromQuery] int? recruiterId)
        => Ok(await _repo.IndicatorsAsync(recruiterId));

    [HttpGet("pipeline")]
    public async Task<ActionResult<IEnumerable<PipelineStageDto>>> Pipeline([FromQuery] int? recruiterId)
        => Ok(await _repo.PipelineAsync(recruiterId));

    [HttpGet("flagged")]
    public async Task<ActionResult<IEnumerable<FlaggedApplicationDto>>> Flagged(
        [FromQuery, Range(1, MaxPage)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20,
        [FromQuery] int? recruiterId = null)
        => Ok(await _repo.FlaggedAsync(page, pageSize, recruiterId));
}
