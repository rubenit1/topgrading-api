using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Constants;
using Topgrading.Api.DTOs.Snapshot;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;
using Topgrading.Api.Services;

namespace Topgrading.Api.Controllers;

/// <summary>
/// The Snapshot: one page summarising a career — salary by position, how each supervisor rated
/// them, why they left and how long they stayed.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class SnapshotController : ApiControllerBase
{
    /// <summary>What fits on one comparison sheet, and what the owner asked for: two or three.</summary>
    private const int MinCompared = 2;
    private const int MaxCompared = 3;

    private readonly SnapshotRepo _repo;
    private readonly AuthRepo _auth;
    private readonly IPhotoTokenService _photoTokens;

    public SnapshotController(SnapshotRepo repo, AuthRepo auth, IPhotoTokenService photoTokens)
    {
        _repo        = repo;
        _auth        = auth;
        _photoTokens = photoTokens;
    }

    [HttpGet("{applicationId:int}"), Authorize(Policy = Perm.SnapshotRead)]
    public async Task<ActionResult<SnapshotDto>> Get(int applicationId)
    {
        var (header, code) = await _repo.HeaderAsync(applicationId);
        if (header is null) return Problem(code!.Value, "Snapshot unavailable");

        if (header.HasPhoto && header.CandidateId > 0)
        {
            var token = _photoTokens.GenerateCandidatePhotoToken(header.CandidateId);
            header = header with { PhotoUrl = $"/api/candidate/{header.CandidateId}/photo?token={token}" };
        }

        var snapshot = await BuildAsync(header, BusinessClock.Today);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.SnapshotGenerated, AuditEntity.Application,
            applicationId, ClientIp);

        return Ok(snapshot);
    }

    /// <summary>
    /// Two or three candidates on one sheet, on a shared scale. This is the use the owner asked
    /// for by name: handing a client the comparison of a shortlist rather than three pages they
    /// have to line up themselves.
    /// </summary>
    [HttpGet("compare"), Authorize(Policy = Perm.SnapshotRead)]
    public async Task<ActionResult<SnapshotComparisonDto>> Compare([FromQuery] string ids)
    {
        if (!TryParseIds(ids, out var applicationIds))
            return Problem(ErrorCode.InvalidPayload,
                "Invalid ids", $"Give between {MinCompared} and {MaxCompared} distinct application ids.");

        var today = BusinessClock.Today;
        var loaded = new List<(SnapshotHeaderDto, IReadOnlyList<SnapshotJobRow>, IReadOnlyList<SnapshotFlagDto>)>();
        int? vacancyId = null;

        foreach (var applicationId in applicationIds)
        {
            var (header, code) = await _repo.HeaderAsync(applicationId);
            if (header is null) return Problem(code!.Value, "Snapshot unavailable");

            // One sheet, one shortlist for one vacancy. Mixing them would hand a client company a
            // page naming a second client, the position being filled there, and a rival's salary
            // history folded into the shared axis — from one wrong id in a query string.
            vacancyId ??= header.VacancyId;
            if (header.VacancyId != vacancyId)
                return Problem(ErrorCode.BusinessRule, "Mixed comparison",
                    "All compared applications must belong to the same vacancy.");

            if (header.HasPhoto && header.CandidateId > 0)
            {
                var token = _photoTokens.GenerateCandidatePhotoToken(header.CandidateId);
                header = header with { PhotoUrl = $"/api/candidate/{header.CandidateId}/photo?token={token}" };
            }

            loaded.Add((header, await _repo.JobsAsync(applicationId), await _repo.FlagsAsync(applicationId)));
        }

        var comparison = SnapshotBuilder.Compare(loaded, today);

        foreach (var applicationId in applicationIds)
            await _auth.WriteAuditAsync(
                CurrentUserId, AuditAction.SnapshotGenerated, AuditEntity.Application,
                applicationId, ClientIp);

        return Ok(comparison);
    }

    // ---------------------------------------------------------------- internals

    private async Task<SnapshotDto> BuildAsync(SnapshotHeaderDto header, DateOnly today)
        => SnapshotBuilder.Build(
            header,
            await _repo.JobsAsync(header.ApplicationId),
            await _repo.FlagsAsync(header.ApplicationId),
            today);

    /// <summary>
    /// Parsed here rather than bound as an array: a repeated id would put the same candidate on
    /// the sheet twice, and a malformed list has to be a 400 instead of a silently shorter one.
    /// </summary>
    private static bool TryParseIds(string? raw, out IReadOnlyList<int> ids)
    {
        ids = [];
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var parts = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        // Counted before parsing: a caller pasting a thousand ids gets one comparison instead of
        // a thousand iterations of work thrown away at the end.
        if (parts.Length is < MinCompared or > MaxCompared) return false;

        var parsed = new List<int>();

        foreach (var part in parts)
        {
            if (!int.TryParse(part, out var id) || id <= 0) return false;
            if (parsed.Contains(id)) return false;

            parsed.Add(id);
        }

        ids = parsed;
        return true;
    }
}
