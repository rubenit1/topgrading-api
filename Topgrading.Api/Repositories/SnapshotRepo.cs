using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Snapshot;
using Topgrading.Api.Helpers;
using Topgrading.Api.Services;

namespace Topgrading.Api.Repositories;

/// <summary>
/// The rows the Snapshot is drawn from. Reads only: the chart is derived from the frozen form
/// every time it is asked for, never stored, so it cannot drift from the data behind it.
/// </summary>
public sealed class SnapshotRepo
{
    private readonly string _cs;

    public SnapshotRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    /// <summary>Header, or the reason the chart cannot be drawn (not found / not submitted).</summary>
    public async Task<(SnapshotHeaderDto? Header, int? Code)> HeaderAsync(int applicationId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<HeaderRow>(
            "SELECT * FROM fn_snapshot_header(@applicationId)", new { applicationId });

        if (row is null) return (null, ErrorCode.NotFound);
        if (row.Code is { } code) return (null, code);

        return (new SnapshotHeaderDto
        {
            ApplicationId     = row.ApplicationId!.Value,
            CandidateId       = row.CandidateId ?? 0,
            VacancyId         = row.VacancyId ?? 0,
            ClientId          = row.ClientId ?? 0,
            CandidateName     = row.CandidateName ?? string.Empty,
            ClientName        = row.ClientName ?? string.Empty,
            PositionName      = row.PositionName ?? string.Empty,
            StatusCode        = row.StatusCode ?? string.Empty,
            StatusName        = row.StatusName ?? string.Empty,
            SubmittedAt       = row.SubmittedAt,
            CompetencyAverage = row.CompetencyAverage,
            ExamScore         = row.ExamScore,
            DecisionReason    = row.DecisionReason,
            DecidedAt         = row.DecidedAt,
            SalaryExpectation = row.SalaryExpectation,
            HasPhoto          = row.HasPhoto
        }, null);
    }

    public async Task<IReadOnlyList<SnapshotJobRow>> JobsAsync(int applicationId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<SnapshotJobRow>(
            "SELECT * FROM fn_snapshot_job_list(@applicationId)", new { applicationId })).ToList();
    }

    public async Task<IReadOnlyList<SnapshotFlagDto>> FlagsAsync(int applicationId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<SnapshotFlagDto>(
            "SELECT * FROM fn_snapshot_flag_list(@applicationId)", new { applicationId })).ToList();
    }

    private sealed record HeaderRow
    {
        public int?      ApplicationId     { get; init; }
        public int?      CandidateId       { get; init; }
        public int?      VacancyId         { get; init; }
        public int?      ClientId          { get; init; }
        public string?   CandidateName     { get; init; }
        public string?   ClientName        { get; init; }
        public string?   PositionName      { get; init; }
        public string?   StatusCode        { get; init; }
        public string?   StatusName        { get; init; }
        public DateTime? SubmittedAt       { get; init; }
        public decimal?  CompetencyAverage { get; init; }
        public short?    ExamScore         { get; init; }
        public string?   DecisionReason    { get; init; }
        public DateTime? DecidedAt         { get; init; }
        public decimal?  SalaryExpectation { get; init; }
        public bool      HasPhoto          { get; init; }
        public int?      Code              { get; init; }
    }
}
