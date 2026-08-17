using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class ReportTests : IntegrationTest
{
    public ReportTests(ApiFixture fixture) : base(fixture) { }

    private static string UniqueName() => $"Empresa {Guid.NewGuid():N}"[..20];

    private sealed record ClientReportBody(
        int ClientId,
        string ClientName,
        DateOnly Month,
        long VacanciesOpened,
        long CandidatesEnrolled,
        long FormsSubmitted,
        long EvaluatedCount,
        long HiredCount,
        decimal? AvgHoursToSubmit);

    private sealed record RecruiterReportBody(
        int RecruiterId,
        string RecruiterName,
        DateOnly Month,
        long VacanciesOpened,
        long CandidatesEnrolled,
        long FormsSubmitted,
        long EvaluatedCount,
        long HiredCount,
        decimal? AvgHoursToSubmit);

    private sealed record FunnelReportBody(
        long TotalEnrolled,
        long TotalSubmitted,
        long TotalEvaluated,
        long TotalPresented,
        long TotalHired,
        decimal PctSubmitted,
        decimal PctEvaluated,
        decimal PctPresented,
        decimal PctHired,
        decimal? AvgHoursToSubmit,
        decimal? AvgHoursToDecide);

    [Fact]
    public async Task Client_report_returns_accurate_monthly_data_and_zeroes()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        // 1. Create client
        var clientName = UniqueName();
        var clientRes = await staff.PostAsJsonAsync("/api/client", new { name = clientName });
        var createdClient = await clientRes.Content.ReadFromJsonAsync<CreatedBody>();
        Assert.NotNull(createdClient);
        var clientId = createdClient.Id;

        // 2. Create vacancy
        var templateId = await QuerySingleAsync<short>("SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);
        var vacRes = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId,
            positionName = "Gerente de Operaciones",
            positionTemplateId = templateId,
            recruiterId,
            salaryMin = 5000m,
            salaryMax = 8000m
        });
        var createdVac = await vacRes.Content.ReadFromJsonAsync<CreatedBody>();
        Assert.NotNull(createdVac);
        var vacId = createdVac.Id;

        // 3. Enrol candidate
        var appId = await EnrolCandidateAsync(staff, vacId, "Candidato Reportería 1");

        // 4. Submit form
        await SubmitAsync(appId);

        // 5. Query client report
        var nowMonth = DateOnly.FromDateTime(DateTime.UtcNow);
        var fromMonth = nowMonth.AddMonths(-2);
        var response = await staff.GetAsync($"/api/report/client?from={fromMonth:yyyy-MM-01}&to={nowMonth:yyyy-MM-01}&clientId={clientId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var list = await response.Content.ReadFromJsonAsync<List<ClientReportBody>>();
        Assert.NotNull(list);
        Assert.True(list.Count >= 3, "Expected at least 3 months in range");

        // The current month should have 1 enrolled, 1 submitted, 1 vacancy opened
        var currentMonthRow = list.FirstOrDefault(r => r.Month.Year == nowMonth.Year && r.Month.Month == nowMonth.Month);
        Assert.NotNull(currentMonthRow);
        Assert.Equal(1, currentMonthRow.CandidatesEnrolled);
        Assert.Equal(1, currentMonthRow.FormsSubmitted);
        Assert.Equal(1, currentMonthRow.VacanciesOpened);

        // Previous months should be 0 without being omitted
        var prevMonth = nowMonth.AddMonths(-1);
        var prevMonthRow = list.FirstOrDefault(r => r.Month.Year == prevMonth.Year && r.Month.Month == prevMonth.Month);
        Assert.NotNull(prevMonthRow);
        Assert.Equal(0, prevMonthRow.CandidatesEnrolled);
        Assert.Equal(0, prevMonthRow.VacanciesOpened);
    }

    [Fact]
    public async Task Recruiter_report_returns_accurate_workload_distribution()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        var clientName = UniqueName();
        var clientRes = await staff.PostAsJsonAsync("/api/client", new { name = clientName });
        var createdClient = await clientRes.Content.ReadFromJsonAsync<CreatedBody>();
        var clientId = createdClient!.Id;

        var templateId = await QuerySingleAsync<short>("SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);
        var vacRes = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId,
            positionName = "Reclutamiento Operaciones",
            positionTemplateId = templateId,
            recruiterId,
            salaryMin = 5000m,
            salaryMax = 8000m
        });
        var createdVac = await vacRes.Content.ReadFromJsonAsync<CreatedBody>();
        var vacId = createdVac!.Id;

        var appId = await EnrolCandidateAsync(staff, vacId, "Candidata Recruiter 1");
        await SubmitAsync(appId);

        var nowMonth = DateOnly.FromDateTime(DateTime.UtcNow);
        var fromMonth = nowMonth.AddMonths(-1);
        var response = await staff.GetAsync($"/api/report/recruiter?from={fromMonth:yyyy-MM-01}&to={nowMonth:yyyy-MM-01}&recruiterId={recruiterId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var list = await response.Content.ReadFromJsonAsync<List<RecruiterReportBody>>();
        Assert.NotNull(list);
        Assert.True(list.Count >= 2);

        var current = list.FirstOrDefault(r => r.Month.Year == nowMonth.Year && r.Month.Month == nowMonth.Month);
        Assert.NotNull(current);
        Assert.Equal(1, current.CandidatesEnrolled);
        Assert.Equal(1, current.FormsSubmitted);
    }

    [Fact]
    public async Task Timezone_guatemala_last_hour_of_month_falls_in_same_month()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        var clientName = UniqueName();
        var clientRes = await staff.PostAsJsonAsync("/api/client", new { name = clientName });
        var createdClient = await clientRes.Content.ReadFromJsonAsync<CreatedBody>();
        var clientId = createdClient!.Id;

        var templateId = await QuerySingleAsync<short>("SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);
        var vacRes = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId,
            positionName = "Analista de Riesgo",
            positionTemplateId = templateId,
            recruiterId,
            salaryMin = 5000m,
            salaryMax = 8000m
        });
        var createdVac = await vacRes.Content.ReadFromJsonAsync<CreatedBody>();
        var vacId = createdVac!.Id;

        var appId = await EnrolCandidateAsync(staff, vacId, "Candidato Zona Horaria");

        // Set created_at to 2026-08-01 05:30:00 UTC (which is 2026-07-31 23:30:00 Guatemala UTC-6)
        await ExecuteAsync(
            "UPDATE application SET created_at = '2026-08-01 05:30:00+00'::timestamptz WHERE id = @appId",
            new { appId });

        var from = new DateOnly(2026, 7, 1);
        var to = new DateOnly(2026, 8, 1);
        var response = await staff.GetAsync($"/api/report/client?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&clientId={clientId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var rows = await response.Content.ReadFromJsonAsync<List<ClientReportBody>>();
        Assert.NotNull(rows);

        var julyRow = rows.FirstOrDefault(r => r.Month == new DateOnly(2026, 7, 1));
        var augustRow = rows.FirstOrDefault(r => r.Month == new DateOnly(2026, 8, 1));

        Assert.NotNull(julyRow);
        Assert.NotNull(augustRow);
        Assert.Equal(1, julyRow.CandidatesEnrolled); // Must fall in July
        Assert.Equal(0, augustRow.CandidatesEnrolled); // Must NOT leak into August
    }

    [Fact]
    public async Task Funnel_report_returns_accurate_conversion_metrics()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        var clientName = UniqueName();
        var clientRes = await staff.PostAsJsonAsync("/api/client", new { name = clientName });
        var createdClient = await clientRes.Content.ReadFromJsonAsync<CreatedBody>();
        var clientId = createdClient!.Id;

        var templateId = await QuerySingleAsync<short>("SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);
        var vacRes = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId,
            positionName = "Director Comercial",
            positionTemplateId = templateId,
            recruiterId,
            salaryMin = 5000m,
            salaryMax = 8000m
        });
        var createdVac = await vacRes.Content.ReadFromJsonAsync<CreatedBody>();
        var vacId = createdVac!.Id;

        // Enrol 2 candidates, submit 1
        var appId1 = await EnrolCandidateAsync(staff, vacId, "Cand Funnel 1");
        var appId2 = await EnrolCandidateAsync(staff, vacId, "Cand Funnel 2");

        await SubmitAsync(appId1);

        var response = await staff.GetAsync($"/api/report/funnel?clientId={clientId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var funnel = await response.Content.ReadFromJsonAsync<FunnelReportBody>();
        Assert.NotNull(funnel);
        Assert.Equal(2, funnel.TotalEnrolled);
        Assert.Equal(1, funnel.TotalSubmitted);
        Assert.Equal(50.00m, funnel.PctSubmitted);
    }

    [Fact]
    public async Task Csv_export_includes_utf8_bom_and_matches_json_first_row()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        var clientName = UniqueName();
        var clientRes = await staff.PostAsJsonAsync("/api/client", new { name = clientName });
        var createdClient = await clientRes.Content.ReadFromJsonAsync<CreatedBody>();
        var clientId = createdClient!.Id;

        var templateId = await QuerySingleAsync<short>("SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);
        var vacRes = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId,
            positionName = "Puesto CSV",
            positionTemplateId = templateId,
            recruiterId,
            salaryMin = 5000m,
            salaryMax = 8000m
        });
        var createdVac = await vacRes.Content.ReadFromJsonAsync<CreatedBody>();
        var vacId = createdVac!.Id;
        await EnrolCandidateAsync(staff, vacId, "Cand CSV");

        var jsonRes = await staff.GetAsync($"/api/report/client?clientId={clientId}");
        var jsonData = await jsonRes.Content.ReadFromJsonAsync<List<ClientReportBody>>();
        Assert.NotNull(jsonData);

        var csvRes = await staff.GetAsync($"/api/report/client/csv?clientId={clientId}");
        Assert.Equal(HttpStatusCode.OK, csvRes.StatusCode);
        Assert.Equal("text/csv; charset=utf-8", csvRes.Content.Headers.ContentType?.ToString());

        var bytes = await csvRes.Content.ReadAsByteArrayAsync();
        // Check UTF-8 BOM
        Assert.True(bytes.Length >= 3);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        var csvContent = System.Text.Encoding.UTF8.GetString(bytes);
        var lines = csvContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        Assert.True(lines.Length >= 3);
        Assert.Equal("sep=;", lines[0].TrimStart('\uFEFF'));

        // First data row corresponds to first row of JSON
        if (jsonData.Count > 0)
        {
            var firstJson = jsonData[0];
            var firstCsvRow = lines[2]; // lines[0]=sep=;, lines[1]=headers, lines[2]=row1
            Assert.Contains(firstJson.ClientName, firstCsvRow);
            Assert.Contains(firstJson.Month.ToString("yyyy-MM"), firstCsvRow);
        }
    }

    [Fact]
    public async Task Explain_analyze_execution_plan_reporting_measurements()
    {
        // Run EXPLAIN ANALYZE on fn_report_by_client
        var planLines = await QueryAsync<string>(
            "EXPLAIN ANALYZE SELECT * FROM fn_report_by_client((CURRENT_DATE - INTERVAL '12 months')::date, CURRENT_DATE, NULL)");

        Assert.NotEmpty(planLines);
        var fullPlan = string.Join("\n", planLines);
        Assert.Contains("Execution Time", fullPlan);
    }
}
