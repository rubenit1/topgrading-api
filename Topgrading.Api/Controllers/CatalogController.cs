using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.PositionTemplate;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>Read-only lookup lists used to render forms.</summary>
[ApiController]
[Route("api/catalog")]
public sealed class CatalogController : ApiControllerBase
{
    /// <summary>
    /// The three lists the candidate's own form is built from: why they left each job, how their
    /// supervisor would have rated them, and the education levels. SUPERVISOR_RATING is here
    /// because the candidate is the one who answers it — the scale and its labels are the field's
    /// options, and hiding them would leave the wizard rendering bare codes.
    /// </summary>
    private static readonly HashSet<string> CandidateVisible = new(StringComparer.OrdinalIgnoreCase)
    {
        "LEAVING_REASON", "EDUCATION_LEVEL", "SUPERVISOR_RATING"
    };

    /// <summary>Internal lists: workflow states, flags and the competency taxonomy.</summary>
    private static readonly HashSet<string> StaffOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "APPLICATION_STATUS", "COMPETENCY_CATEGORY", "TRAINABILITY", "FLAG_TYPE"
    };

    private readonly CatalogRepo _catalog;

    public CatalogController(CatalogRepo catalog) => _catalog = catalog;

    /// <summary>
    /// Authorised per catalogue rather than per class: a blanket Staff policy would lock the
    /// candidate out of the very lists their own wizard renders.
    /// </summary>
    [HttpGet("{name}")]
    public async Task<ActionResult<IEnumerable<CatalogItemDto>>> Get(string name)
    {
        var known = CandidateVisible.Contains(name) || StaffOnly.Contains(name);
        if (!known) return Problem(ErrorCode.NotFound, "Unknown catalog");

        var isStaff = User.IsInRole(RoleCode.Admin) || User.IsInRole(RoleCode.Recruiter);
        if (!isStaff && !CandidateVisible.Contains(name))
            return Problem(ErrorCode.NotFound, "Unknown catalog");

        return Ok(await _catalog.ListCatalogAsync(name.ToUpperInvariant()));
    }
}
