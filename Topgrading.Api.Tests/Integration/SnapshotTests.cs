using System.Net;
using System.Net.Http.Json;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class SnapshotTests : IntegrationTest
{
    public SnapshotTests(ApiFixture fixture) : base(fixture) { }

    // ---------------------------------------------------------------- access control

    [Theory]
    [InlineData("/api/snapshot/1")]
    [InlineData("/api/snapshot/compare?ids=1,2")]
    public async Task Anonymous_and_candidate_callers_are_refused(string url)
    {
        // The Snapshot is a whole career on one page, and it is what gets emailed to a client
        // company. The candidate has no business generating it.
        var anonymous = await _fixture.CreateAnonymousClient().GetAsync(url);
        var candidate = await _fixture.CreateClientFor(RoleCode.Candidate).GetAsync(url);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, candidate.StatusCode);
    }

    [Fact]
    public async Task An_unknown_application_returns_not_found()
    {
        var staff = await StaffClientAsync();

        var response = await staff.GetAsync("/api/snapshot/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_form_that_has_not_been_submitted_has_no_chart_yet()
    {
        // Drawn from a form the candidate is still editing, the chart would contradict itself
        // between one refresh and the next — and it may already have been sent to the client.
        var (staff, applicationId) = await SeedAsync(submitted: false);

        var response = await staff.GetAsync($"/api/snapshot/{applicationId}");
        var problem  = await response.Content.ReadFromJsonAsync<ProblemBody>();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ErrorCode.NotSubmittedYet, problem!.ErrorCode);
    }

    // ---------------------------------------------------------------- the chart

    [Fact]
    public async Task The_chart_carries_the_header_the_blocks_and_the_bands()
    {
        var (staff, applicationId) = await SeedAsync();

        var snapshot = await staff.GetFromJsonAsync<SnapshotBody>($"/api/snapshot/{applicationId}");

        Assert.Equal("Ana López", snapshot!.Header.CandidateName);
        Assert.Equal("Gerente", snapshot.Header.PositionName);

        Assert.Equal(3, snapshot.Blocks.Length);
        Assert.Equal(["A", "B", "C"], snapshot.Companies.Select(c => c.Letter));
        Assert.Equal([1, 2, 3], snapshot.Blocks.Select(b => b.PositionNumber));

        // Each band has what it needs to be drawn without a second call.
        Assert.All(snapshot.Blocks, b => Assert.StartsWith("#", b.RatingColorHex));
        Assert.All(snapshot.Blocks, b => Assert.False(string.IsNullOrWhiteSpace(b.LeavingReasonLabel)));

        // The seeded history leaves a year uncovered between the second and third job.
        var gap = Assert.Single(snapshot.Gaps);
        Assert.Equal(12, gap.Months);
    }

    [Fact]
    public async Task The_current_job_runs_to_today_and_the_scale_covers_every_salary()
    {
        var (staff, applicationId) = await SeedAsync();

        var snapshot = await staff.GetFromJsonAsync<SnapshotBody>($"/api/snapshot/{applicationId}");

        var current = Assert.Single(snapshot!.Blocks.Where(b => b.IsCurrent));
        Assert.Equal(snapshot.GeneratedOn, current.EndDate);

        Assert.True(snapshot.Salary.Min < snapshot.Blocks.Min(b => b.MonthlySalary));
        Assert.True(snapshot.Salary.Max >= snapshot.Blocks.Max(b => b.MonthlySalary));
    }

    [Fact]
    public async Task The_header_does_not_carry_the_candidates_identity_document()
    {
        // This header is what gets exported and sent to the client company; their DPI is not
        // the client's to receive.
        var (staff, applicationId) = await SeedAsync();
        var dpi = await QuerySingleAsync<string>(
            @"SELECT c.national_id FROM candidate c
                JOIN application a ON a.candidate_id = c.id WHERE a.id = @applicationId",
            new { applicationId });

        var body = await (await staff.GetAsync($"/api/snapshot/{applicationId}")).Content.ReadAsStringAsync();

        Assert.DoesNotContain(dpi, body);
    }

    [Fact]
    public async Task Generating_a_snapshot_leaves_a_trace()
    {
        var staffId = await SeedUserAsync(RoleCode.Recruiter);
        var staff   = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);
        var applicationId = await SeedHistoryAsync(staff, await SeedVacancyAsync(staff), submitted: true);

        await staff.GetAsync($"/api/snapshot/{applicationId}");

        var audited = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action AND entity_id = @applicationId AND app_user_id = @staffId",
            new { action = AuditAction.SnapshotGenerated, applicationId, staffId });

        Assert.Equal(1, audited);
    }

    // ---------------------------------------------------------------- comparison

    [Theory]
    [InlineData("")]
    [InlineData("1")]              // one candidate is not a comparison
    [InlineData("1,2,3,4")]        // four do not fit on the sheet
    [InlineData("1,1")]            // the same candidate twice
    [InlineData("1,dos")]
    [InlineData("1,-2")]
    public async Task A_comparison_of_the_wrong_shape_is_refused(string ids)
    {
        var staff = await StaffClientAsync();

        var response = await staff.GetAsync($"/api/snapshot/compare?ids={ids}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Compared_candidates_are_drawn_on_one_shared_scale()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var modest = await SeedHistoryAsync(staff, vacancyId, submitted: true, salaryFactor: 1);
        var senior = await SeedHistoryAsync(staff, vacancyId, submitted: true, salaryFactor: 6);

        var comparison = await staff.GetFromJsonAsync<ComparisonBody>(
            $"/api/snapshot/compare?ids={modest},{senior}");

        Assert.Equal(2, comparison!.Snapshots.Length);
        Assert.All(comparison.Snapshots, s => Assert.Equal(comparison.Salary.Max, s.Salary.Max));
        Assert.All(comparison.Snapshots, s => Assert.Equal(comparison.Salary.Min, s.Salary.Min));
        Assert.All(comparison.Snapshots, s => Assert.Equal(comparison.Timeline.From, s.Timeline.From));

        // The scale is the one that fits the higher earner, so the two histories can be read
        // against each other rather than each against itself.
        Assert.True(comparison.Salary.Max >= comparison.Snapshots.SelectMany(s => s.Blocks)
                                                       .Max(b => b.MonthlySalary));
    }

    [Fact]
    public async Task A_comparison_refuses_as_a_whole_if_one_candidate_has_not_submitted()
    {
        // Half a sheet is worse than none: the recruiter would send it without noticing.
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var ready   = await SeedHistoryAsync(staff, vacancyId, submitted: true);
        var pending = await SeedHistoryAsync(staff, vacancyId, submitted: false);

        var response = await staff.GetAsync($"/api/snapshot/compare?ids={ready},{pending}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Candidates_of_different_vacancies_are_not_put_on_the_same_sheet()
    {
        // This sheet is emailed to a client company. Mixing vacancies would name a second client
        // on it, say what position is being filled there, and fold a rival's salary history into
        // the shared axis — all from one wrong id in a query string.
        var staff = await StaffClientAsync();
        var here  = await SeedHistoryAsync(staff, await SeedVacancyAsync(staff), submitted: true);
        var there = await SeedHistoryAsync(staff, await SeedVacancyAsync(staff), submitted: true);

        var response = await staff.GetAsync($"/api/snapshot/compare?ids={here},{there}");
        var problem  = await response.Content.ReadFromJsonAsync<ProblemBody>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ErrorCode.BusinessRule, problem!.ErrorCode);
    }

    [Fact]
    public async Task An_unknown_candidate_in_a_comparison_is_not_found_and_leaves_no_trace()
    {
        var staffId = await SeedUserAsync(RoleCode.Recruiter);
        var staff   = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);
        var known   = await SeedHistoryAsync(staff, await SeedVacancyAsync(staff), submitted: true);

        var response = await staff.GetAsync($"/api/snapshot/compare?ids={known},999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        // Nothing was drawn, so nothing should look in the log as though it had been.
        var audited = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action AND app_user_id = @staffId",
            new { action = AuditAction.SnapshotGenerated, staffId });
        Assert.Equal(0, audited);
    }

    [Fact]
    public async Task A_comparison_leaves_a_trace_for_every_candidate_on_the_sheet()
    {
        var staffId   = await SeedUserAsync(RoleCode.Recruiter);
        var staff     = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);
        var vacancyId = await SeedVacancyAsync(staff);
        var first  = await SeedHistoryAsync(staff, vacancyId, submitted: true);
        var second = await SeedHistoryAsync(staff, vacancyId, submitted: true);

        await staff.GetAsync($"/api/snapshot/compare?ids={first},{second}");

        var audited = await QueryAsync<int>(
            @"SELECT entity_id FROM audit_event
               WHERE action = @action AND app_user_id = @staffId ORDER BY entity_id",
            new { action = AuditAction.SnapshotGenerated, staffId });

        Assert.Equal(new[] { first, second }.OrderBy(id => id), audited);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<(HttpClient Staff, int ApplicationId)> SeedAsync(bool submitted = true)
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);

        return (staff, await SeedHistoryAsync(staff, vacancyId, submitted));
    }

    /// <summary>
    /// Three jobs at three employers, one still current, with a year uncovered in the middle:
    /// enough history for every band of the chart to have something to draw.
    /// </summary>
    private async Task<int> SeedHistoryAsync(
        HttpClient staff, int vacancyId, bool submitted, int salaryFactor = 1)
    {
        var applicationId = await EnrolCandidateAsync(staff, vacancyId);

        await ExecuteAsync(
            @"INSERT INTO job (application_id, sort_order, company_name, position_name, start_date,
                               end_date, monthly_salary, leaving_reason_code, supervisor_rating_code,
                               supervisor_name, supervisor_title, supervisor_phone)
              VALUES
                (@applicationId, 1, 'Banco Uno',   'Analista', '2015-01-01', '2018-01-01',
                 @low,  'A', '4', 'Jefe Uno', 'Gerente', '5555-5555'),
                (@applicationId, 2, 'Seguros Dos', 'Jefe',     '2018-02-01', '2020-01-01',
                 @mid,  'C', '2', 'Jefe Dos', 'Director', '5555-5556'),
                (@applicationId, 3, 'Banco Tres',  'Gerente',  '2021-01-01', NULL,
                 @high, 'N', '5', 'Jefe Tres', 'Director', '5555-5557')",
            new
            {
                applicationId,
                low  = 8000m  * salaryFactor,
                mid  = 14000m * salaryFactor,
                high = 25000m * salaryFactor
            });

        if (submitted) await SubmitAsync(applicationId);

        return applicationId;
    }

    [Fact]
    public async Task Snapshot_header_carries_salary_expectation()
    {
        var (staff, applicationId) = await SeedAsync();
        await ExecuteAsync(
            "UPDATE application SET salary_expectation = 18500.00 WHERE id = @applicationId",
            new { applicationId });

        var snapshot = await staff.GetFromJsonAsync<SnapshotBody>($"/api/snapshot/{applicationId}");

        Assert.NotNull(snapshot);
        Assert.Equal(18500.00m, snapshot.Header.SalaryExpectation);
    }

    [Fact]
    public async Task Snapshot_header_carries_has_photo()
    {
        var (staff, applicationId) = await SeedAsync();
        var initialSnapshot = await staff.GetFromJsonAsync<SnapshotBody>($"/api/snapshot/{applicationId}");
        Assert.NotNull(initialSnapshot);
        Assert.False(initialSnapshot.Header.HasPhoto);

        await ExecuteAsync(
            @"UPDATE candidate SET photo_path = 'photos/test.jpg'
               WHERE id = (SELECT candidate_id FROM application WHERE id = @applicationId)",
            new { applicationId });

        var updatedSnapshot = await staff.GetFromJsonAsync<SnapshotBody>($"/api/snapshot/{applicationId}");
        Assert.NotNull(updatedSnapshot);
        Assert.True(updatedSnapshot.Header.HasPhoto);
        Assert.NotNull(updatedSnapshot.Header.PhotoUrl);
        Assert.Contains($"/api/candidate/{updatedSnapshot.Header.CandidateId}/photo?token=", updatedSnapshot.Header.PhotoUrl);
    }

    [Fact]
    public async Task Snapshot_never_exposes_national_id_or_dpi()
    {
        var (staff, applicationId) = await SeedAsync();
        var rawJson = await staff.GetStringAsync($"/api/snapshot/{applicationId}");

        // DPI or national id must not appear anywhere in the client-facing snapshot payload
        Assert.DoesNotContain("dpi", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("nationalId", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("national_id", rawJson, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record SnapshotBody(
        HeaderBody Header, DateOnly GeneratedOn, TimelineBody Timeline, SalaryBody Salary,
        CompanyBody[] Companies, BlockBody[] Blocks, GapBody[] Gaps, FlagBody[] Flags);

    private sealed record HeaderBody(int ApplicationId, int CandidateId, string CandidateName, string ClientName,
                                     string PositionName, string StatusCode, decimal? SalaryExpectation, bool HasPhoto,
                                     string? PhotoUrl);
    private sealed record TimelineBody(DateOnly From, DateOnly To, int[] Years);
    private sealed record SalaryBody(decimal Min, decimal Max, decimal Step, decimal[] Ticks);
    private sealed record CompanyBody(string Letter, string Name);
    private sealed record BlockBody(int JobId, int PositionNumber, string CompanyLetter,
                                    string CompanyName, DateOnly StartDate, DateOnly EndDate,
                                    bool IsCurrent, decimal MonthlySalary, int Months,
                                    string LeavingReasonCode, string LeavingReasonLabel,
                                    string SupervisorRatingCode, string RatingColorHex);
    private sealed record GapBody(DateOnly From, DateOnly To, int Months);
    private sealed record FlagBody(string Code, string Name, string? Detail);
    private sealed record ComparisonBody(DateOnly GeneratedOn, TimelineBody Timeline,
                                         SalaryBody Salary, SnapshotBody[] Snapshots);
}
