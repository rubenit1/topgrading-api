using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Constants;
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
    /// Lists the candidate's own form is built from: why they left each job, how their
    /// supervisor would have rated them, education levels, universities, and education statuses.
    /// </summary>
    private static readonly HashSet<string> CandidateVisible = new(StringComparer.OrdinalIgnoreCase)
    {
        "LEAVING_REASON", "EDUCATION_LEVEL", "SUPERVISOR_RATING", "UNIVERSITY", "EDUCATION_STATUS"
    };

    /// <summary>Internal lists: workflow states, flags, the competency taxonomy, and why a
    /// vacancy closed — never shown to a candidate.</summary>
    private static readonly HashSet<string> StaffOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "APPLICATION_STATUS", "COMPETENCY_CATEGORY", "TRAINABILITY", "FLAG_TYPE",
        "VACANCY_CLOSE_REASON"
    };

    private readonly CatalogRepo _catalog;
    private readonly IAuthorizationService _authorization;

    public CatalogController(CatalogRepo catalog, IAuthorizationService authorization)
    {
        _catalog       = catalog;
        _authorization = authorization;
    }

    /// <summary>
    /// Authorised per catalogue rather than per class: a blanket Staff policy would lock the
    /// candidate out of the very lists their own wizard renders. The internal lists need
    /// CATALOG_READ, which by role is exactly ADMIN + RECRUITER (the former "is staff" check),
    /// evaluated by the same policy as every other endpoint so a per-user override applies here too.
    /// </summary>
    [HttpGet("{name}")]
    public async Task<ActionResult<IEnumerable<CatalogItemDto>>> Get(string name)
    {
        var known = CandidateVisible.Contains(name) || StaffOnly.Contains(name);
        if (!known) return Problem(ErrorCode.NotFound, "Unknown catalog");

        if (!CandidateVisible.Contains(name)
            && !(await _authorization.AuthorizeAsync(User, Perm.CatalogRead)).Succeeded)
            return Problem(ErrorCode.NotFound, "Unknown catalog");

        return Ok(await _catalog.ListCatalogAsync(name.ToUpperInvariant()));
    }

    /// <summary>
    /// Returns valid education statuses for a given education level (or all levels if omitted).
    /// Used by candidate wizards and staff viewers alike.
    /// </summary>
    [HttpGet("education-levels/statuses")]
    public async Task<ActionResult<IEnumerable<EducationLevelStatusDto>>> AllLevelStatuses()
        => Ok(await _catalog.ListEducationLevelStatusesAsync());

    [HttpGet("education-levels/{levelId:int}/statuses")]
    public async Task<ActionResult<IEnumerable<EducationLevelStatusDto>>> LevelStatuses(short levelId)
        => Ok(await _catalog.ListEducationLevelStatusesAsync(levelId));
}
