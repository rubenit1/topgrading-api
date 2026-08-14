using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Report;

namespace Topgrading.Api.Repositories;

public sealed class ReportRepo
{
    private const string FnClientReport =
        "SELECT client_id AS ClientId, client_name AS ClientName, month AS Month, " +
        "vacancies_opened AS VacanciesOpened, candidates_enrolled AS CandidatesEnrolled, " +
        "forms_submitted AS FormsSubmitted, evaluated_count AS EvaluatedCount, " +
        "hired_count AS HiredCount, avg_hours_to_submit AS AvgHoursToSubmit " +
        "FROM fn_report_by_client(@from, @to, @clientId)";

    private const string FnRecruiterReport =
        "SELECT recruiter_id AS RecruiterId, recruiter_name AS RecruiterName, month AS Month, " +
        "vacancies_opened AS VacanciesOpened, candidates_enrolled AS CandidatesEnrolled, " +
        "forms_submitted AS FormsSubmitted, evaluated_count AS EvaluatedCount, " +
        "hired_count AS HiredCount, avg_hours_to_submit AS AvgHoursToSubmit " +
        "FROM fn_report_by_recruiter(@from, @to, @recruiterId)";

    private const string FnFunnelReport =
        "SELECT total_enrolled AS TotalEnrolled, total_submitted AS TotalSubmitted, " +
        "total_evaluated AS TotalEvaluated, total_presented AS TotalPresented, " +
        "total_hired AS TotalHired, pct_submitted AS PctSubmitted, " +
        "pct_evaluated AS PctEvaluated, pct_presented AS PctPresented, " +
        "pct_hired AS PctHired, avg_hours_to_submit AS AvgHoursToSubmit, " +
        "avg_hours_to_decide AS AvgHoursToDecide " +
        "FROM fn_report_funnel(@from, @to, @clientId, @recruiterId)";

    private readonly string _cs;

    public ReportRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    public async Task<IReadOnlyList<ClientReportRowDto>> GetClientReportAsync(DateOnly? from, DateOnly? to, int? clientId)
    {
        using var conn = Open();
        var rows = await conn.QueryAsync<ClientReportRowDto>(
            FnClientReport,
            new { from, to, clientId });
        return rows.ToList();
    }

    public async Task<IReadOnlyList<RecruiterReportRowDto>> GetRecruiterReportAsync(DateOnly? from, DateOnly? to, int? recruiterId)
    {
        using var conn = Open();
        var rows = await conn.QueryAsync<RecruiterReportRowDto>(
            FnRecruiterReport,
            new { from, to, recruiterId });
        return rows.ToList();
    }

    public async Task<FunnelReportDto?> GetFunnelReportAsync(DateOnly? from, DateOnly? to, int? clientId, int? recruiterId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<FunnelReportDto>(
            FnFunnelReport,
            new { from, to, clientId, recruiterId });
    }
}
