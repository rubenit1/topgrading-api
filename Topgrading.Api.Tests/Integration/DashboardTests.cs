using System.Net;
using System.Net.Http.Json;
using Topgrading.Api.Helpers;
using Topgrading.Api.Services;

namespace Topgrading.Api.Tests.Integration;

public sealed class DashboardTests : IntegrationTest
{
    public DashboardTests(ApiFixture fixture) : base(fixture) { }

    [Theory]
    [InlineData("/api/dashboard")]
    [InlineData("/api/dashboard/pipeline")]
    [InlineData("/api/dashboard/flagged")]
    public async Task Anonymous_and_candidate_callers_are_refused(string url)
    {
        var anonymous = await _fixture.CreateAnonymousClient().GetAsync(url);
        var candidate = await _fixture.CreateClientFor(RoleCode.Candidate).GetAsync(url);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, candidate.StatusCode);
    }

    [Fact]
    public async Task An_application_waiting_on_the_candidate_is_counted_as_such()
    {
        // Counts are global — the three recruiters share one database on purpose — so the test
        // asserts on the movement it causes, never on the absolute number.
        var staff  = await StaffClientAsync();
        var before = await staff.GetFromJsonAsync<IndicatorsBody>("/api/dashboard");

        var applicationId = await SeedApplicationAsync(staff, submitted: false);

        var invited = await staff.GetFromJsonAsync<IndicatorsBody>("/api/dashboard");
        Assert.Equal(before!.AwaitingForm + 1, invited!.AwaitingForm);
        Assert.Equal(before.ActiveApplications + 1, invited.ActiveApplications);

        await ExecuteAsync(
            @"UPDATE application SET submitted_at = now(),
                  status_id = (SELECT id FROM application_status WHERE code = 'COMPLETED')
               WHERE id = @applicationId", new { applicationId });

        var submitted = await staff.GetFromJsonAsync<IndicatorsBody>("/api/dashboard");
        Assert.Equal(before.AwaitingForm, submitted!.AwaitingForm);
        Assert.Equal(before.AwaitingEvaluation + 1, submitted.AwaitingEvaluation);
    }

    [Fact]
    public async Task A_closed_process_stops_counting_as_active()
    {
        var staff  = await StaffClientAsync();
        var applicationId = await SeedApplicationAsync(staff, submitted: true);
        var before = await staff.GetFromJsonAsync<IndicatorsBody>("/api/dashboard");

        await ExecuteAsync(
            @"UPDATE application
                 SET status_id = (SELECT id FROM application_status WHERE code = 'REJECTED')
               WHERE id = @applicationId", new { applicationId });

        var after = await staff.GetFromJsonAsync<IndicatorsBody>("/api/dashboard");

        Assert.Equal(before!.ActiveApplications - 1, after!.ActiveApplications);
    }

    [Fact]
    public async Task The_pipeline_shows_every_stage_including_the_empty_ones()
    {
        // A pipeline that hides its empty stages reads as if they did not exist.
        var staff = await StaffClientAsync();

        var pipeline = await staff.GetFromJsonAsync<StageBody[]>("/api/dashboard/pipeline");

        var codes = pipeline!.Select(s => s.StatusCode).ToArray();
        Assert.Equal(
            ["INVITED", "FILLING", "COMPLETED", "INTERVIEWING", "EVALUATED", "PRESENTED",
             "ACCEPTED", "REJECTED"],
            codes);
        Assert.All(pipeline, s => Assert.True(s.ApplicationCount >= 0));
    }

    [Fact]
    public async Task A_flagged_history_shows_up_with_its_flags_named()
    {
        var staff = await StaffClientAsync();
        var applicationId = await SeedApplicationAsync(staff, submitted: true);

        await ExecuteAsync(
            @"INSERT INTO application_flag (application_id, flag_type_id, detail)
              SELECT @applicationId, ft.id, '2018-01 → 2019-01 (12 months)'
                FROM flag_type ft WHERE ft.code = @code",
            new { applicationId, code = FlagCode.EmploymentGap });

        var flagged = await staff.GetFromJsonAsync<FlaggedBody[]>("/api/dashboard/flagged?pageSize=100");

        var row = Assert.Single(flagged!.Where(f => f.ApplicationId == applicationId));
        Assert.Equal(1, row.FlagCount);
        Assert.Contains(FlagCode.EmploymentGap, row.FlagCodes);
        Assert.Equal("Ana López", row.CandidateName);
        Assert.True(row.TotalCount >= 1);
    }

    [Fact]
    public async Task The_flagged_list_pages()
    {
        var staff = await StaffClientAsync();

        var firstPage = await staff.GetFromJsonAsync<FlaggedBody[]>("/api/dashboard/flagged?page=1&pageSize=1");
        Assert.True(firstPage!.Length <= 1);

        var beyondTheEnd = await staff.GetFromJsonAsync<FlaggedBody[]>(
            "/api/dashboard/flagged?page=9999&pageSize=1");
        Assert.Empty(beyondTheEnd!);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    public async Task A_page_outside_the_limits_is_refused(string query)
    {
        var staff = await StaffClientAsync();

        var response = await staff.GetAsync($"/api/dashboard/flagged?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<int> SeedApplicationAsync(HttpClient staff, bool submitted)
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

        if (submitted)
        {
            await ExecuteAsync(
                @"UPDATE application SET submitted_at = now(),
                      status_id = (SELECT id FROM application_status WHERE code = 'INTERVIEWING')
                   WHERE id = @applicationId", new { applicationId });
        }

        return applicationId;
    }

    private sealed record IndicatorsBody(
        long OpenVacancies, long ActiveApplications, long AwaitingForm, long AwaitingEvaluation,
        long Flagged, long DecidedLast30Days);

    private sealed record StageBody(string StatusCode, string StatusName, short SortOrder,
                                    long ApplicationCount);

    private sealed record FlaggedBody(int ApplicationId, string CandidateName, string PositionName,
                                      string ClientName, string StatusCode, DateTime? SubmittedAt,
                                      long FlagCount, string FlagCodes, long TotalCount);

    private sealed record EnrolBody(int CandidateId, int ApplicationId);
    private sealed record CreatedBody(int Id, string Message);
}
