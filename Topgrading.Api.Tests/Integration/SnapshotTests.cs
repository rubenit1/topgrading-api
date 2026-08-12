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
        var applicationId = await SeedApplicationAsync(staff, submitted: true);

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
        var staff = await StaffClientAsync();
        var modest = await SeedApplicationAsync(staff, submitted: true, salaryFactor: 1);
        var senior = await SeedApplicationAsync(staff, submitted: true, salaryFactor: 6);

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
        var staff = await StaffClientAsync();
        var ready   = await SeedApplicationAsync(staff, submitted: true);
        var pending = await SeedApplicationAsync(staff, submitted: false);

        var response = await staff.GetAsync($"/api/snapshot/compare?ids={ready},{pending}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<(HttpClient Staff, int ApplicationId)> SeedAsync(bool submitted = true)
    {
        var staff = await StaffClientAsync();
        return (staff, await SeedApplicationAsync(staff, submitted));
    }

    /// <summary>
    /// Three jobs at two different employers, one still current, with a year uncovered in the
    /// middle: enough history for every band of the chart to have something to draw.
    /// </summary>
    private async Task<int> SeedApplicationAsync(
        HttpClient staff, bool submitted, int salaryFactor = 1)
    {
        var client = await staff.PostAsJsonAsync("/api/client",
            new { name = $"Cliente {Guid.NewGuid():N}"[..24] });
        Assert.Equal(HttpStatusCode.Created, client.StatusCode);
        var clientId = (await client.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var templateId  = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);

        var vacancy = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Gerente", positionTemplateId = templateId, recruiterId
        });
        Assert.Equal(HttpStatusCode.Created, vacancy.StatusCode);
        var vacancyId = (await vacancy.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var enrolled = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = string.Concat(Enumerable.Range(0, 13).Select(_ => Random.Shared.Next(10).ToString())),
            fullName = "Ana López", email = $"cand-{Guid.NewGuid():N}@example.com", vacancyId
        });
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var applicationId = (await enrolled.Content.ReadFromJsonAsync<EnrolBody>())!.ApplicationId;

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

        if (submitted)
        {
            await ExecuteAsync(
                @"UPDATE application SET submitted_at = now(),
                      status_id = (SELECT id FROM application_status WHERE code = 'INTERVIEWING')
                   WHERE id = @applicationId", new { applicationId });
        }

        return applicationId;
    }

    private sealed record SnapshotBody(
        HeaderBody Header, DateOnly GeneratedOn, TimelineBody Timeline, SalaryBody Salary,
        CompanyBody[] Companies, BlockBody[] Blocks, GapBody[] Gaps, FlagBody[] Flags);

    private sealed record HeaderBody(int ApplicationId, string CandidateName, string ClientName,
                                     string PositionName, string StatusCode);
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

    private sealed record EnrolBody(int CandidateId, int ApplicationId);
    private sealed record CreatedBody(int Id, string Message);
}
