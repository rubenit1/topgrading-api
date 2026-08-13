using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Dashboard;

namespace Topgrading.Api.Repositories;

/// <summary>
/// The opening screen. Nothing here filters by recruiter: the three of them share one database
/// by design, and a process nobody is watching is exactly the one that has to show up.
/// </summary>
public sealed class DashboardRepo
{
    private readonly string _cs;

    public DashboardRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    public async Task<DashboardIndicatorsDto> IndicatorsAsync(int? recruiterId = null)
    {
        using var conn = Open();
        return await conn.QuerySingleAsync<DashboardIndicatorsDto>(
            "SELECT * FROM fn_dashboard_indicators(@recruiterId)", new { recruiterId });
    }

    public async Task<IReadOnlyList<PipelineStageDto>> PipelineAsync(int? recruiterId = null)
    {
        using var conn = Open();
        return (await conn.QueryAsync<PipelineStageDto>(
            "SELECT * FROM fn_dashboard_pipeline(@recruiterId)", new { recruiterId })).ToList();
    }

    public async Task<IReadOnlyList<FlaggedApplicationDto>> FlaggedAsync(int page, int pageSize, int? recruiterId = null)
    {
        using var conn = Open();
        return (await conn.QueryAsync<FlaggedApplicationDto>(
            "SELECT * FROM fn_dashboard_flagged_list(@page, @pageSize, @recruiterId)",
            new { page, pageSize, recruiterId })).ToList();
    }
}
