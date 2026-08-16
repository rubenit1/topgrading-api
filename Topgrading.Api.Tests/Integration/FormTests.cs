using System.Net;
using System.Net.Http.Json;
using Dapper;
using SixLabors.ImageSharp;
using Topgrading.Api.Helpers;
using Topgrading.Api.Services;

namespace Topgrading.Api.Tests.Integration;

public sealed class FormTests : IntegrationTest
{
    public FormTests(ApiFixture fixture) : base(fixture) { }

    // ---------------------------------------------------------------- access control

    [Theory]
    [InlineData("GET",    "/api/form/applications")]
    [InlineData("GET",    "/api/form/1")]
    [InlineData("PUT",    "/api/form/1/education")]
    [InlineData("PUT",    "/api/form/1/jobs/1")]
    [InlineData("PUT",    "/api/form/1/salary-expectation")]
    [InlineData("DELETE", "/api/form/1/photo")]
    [InlineData("POST",   "/api/form/1/consent")]
    [InlineData("POST",   "/api/form/1/submit")]
    [InlineData("DELETE", "/api/form/1/jobs/1")]
    public async Task Anonymous_and_staff_callers_are_refused(string method, string url)
    {
        var anonymous = await SendAsync(_fixture.CreateAnonymousClient(), method, url);
        var recruiter = await SendAsync(_fixture.CreateClientFor(RoleCode.Recruiter), method, url);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, recruiter.StatusCode);
    }

    [Fact]
    public async Task Photo_upload_refuses_staff_and_anonymous_callers()
    {
        var anonymous = _fixture.CreateAnonymousClient();
        var recruiter = _fixture.CreateClientFor(RoleCode.Recruiter);

        using var contentAnon = CreatePhotoContent(CreateValidJpegBytes(100, 100), "p.jpg", "image/jpeg");
        var anonRes = await anonymous.PutAsync("/api/form/1/photo", contentAnon);
        Assert.Equal(HttpStatusCode.Unauthorized, anonRes.StatusCode);

        using var contentRecr = CreatePhotoContent(CreateValidJpegBytes(100, 100), "p.jpg", "image/jpeg");
        var recrRes = await recruiter.PutAsync("/api/form/1/photo", contentRecr);
        Assert.Equal(HttpStatusCode.Forbidden, recrRes.StatusCode);
    }

    [Fact]
    public async Task Another_candidates_application_is_indistinguishable_from_one_that_does_not_exist()
    {
        // Telling the two apart would confirm that a given application id belongs to someone.
        var (mine, _, _)       = await SeedCandidateAsync();
        var (_, theirApp, _)   = await SeedCandidateAsync();

        var foreign = await mine.GetAsync($"/api/form/{theirApp}");
        var missing = await mine.GetAsync("/api/form/999999");

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(missing.StatusCode, foreign.StatusCode);
    }

    [Theory]
    [InlineData("PUT",    "jobs/1")]
    [InlineData("DELETE", "jobs/1")]
    [InlineData("PUT",    "education")]
    [InlineData("PUT",    "salary-expectation")]
    [InlineData("DELETE", "photo")]
    [InlineData("POST",   "consent")]
    [InlineData("POST",   "submit")]
    public async Task No_write_route_touches_another_candidates_application(string method, string path)
    {
        // Submit is the one that matters most: it is a one-way door on someone else's file.
        var (mine, _, _)     = await SeedCandidateAsync();
        var (_, theirApp, _) = await SeedCandidateAsync();

        var request = new HttpRequestMessage(new HttpMethod(method), $"/api/form/{theirApp}/{path}");
        if (method is "PUT" or "POST")
            request.Content = JsonContent.Create(new
            {
                educationLevelId = 1, institution = "x", programName = "y",
                companyName = "ACME", positionName = "Analista", startDate = "2020-01-01",
                endDate = "2022-01-01", monthlySalary = 5000, leavingReasonCode = "A",
                supervisorRatingCode = "5", supervisorName = "J", supervisorTitle = "G",
                supervisorPhone = "5555"
            });

        var response = await mine.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_candidate_only_sees_their_own_applications()
    {
        var (mine, myApp, _)  = await SeedCandidateAsync();
        var (_, theirApp, _)  = await SeedCandidateAsync();

        var listed = await mine.GetFromJsonAsync<MyApplicationBody[]>("/api/form/applications");

        Assert.Contains(listed!, a => a.ApplicationId == myApp);
        Assert.DoesNotContain(listed!, a => a.ApplicationId == theirApp);
    }

    // ---------------------------------------------------------------- page saves

    [Fact]
    public async Task Education_is_saved_and_corrected_without_creating_duplicates()
    {
        // Going back a page and fixing an answer is the normal path through a long form.
        var (client, applicationId, _) = await SeedCandidateAsync();
        var levelId = await RequiredLevelIdAsync();

        await client.PutAsJsonAsync($"/api/form/{applicationId}/education",
            new { educationLevelId = levelId, institution = "USAC", programName = "Perito" });
        await client.PutAsJsonAsync($"/api/form/{applicationId}/education",
            new { educationLevelId = levelId, institution = "URL", programName = "Bachillerato" });

        var rows = await QuerySingleAsync<int>(
            "SELECT count(*) FROM education WHERE application_id = @applicationId",
            new { applicationId });
        Assert.Equal(1, rows);

        var stored = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        var level  = stored!.Education.Single(e => e.EducationLevelId == levelId);
        Assert.Equal("URL", level.Institution);
    }

    [Fact]
    public async Task Every_education_level_is_listed_so_the_candidate_sees_what_is_missing()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        var review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");

        Assert.Equal(3, review!.Education.Length);
        Assert.All(review.Education, e => Assert.Null(e.Id));
        Assert.Single(review.Education.Where(e => e.Required));
    }

    [Fact]
    public async Task An_optional_level_filled_by_mistake_can_be_cleared()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        var optional = await QuerySingleAsync<short>(
            "SELECT id FROM education_level WHERE NOT required ORDER BY sort_order LIMIT 1");

        await client.PutAsJsonAsync($"/api/form/{applicationId}/education",
            new { educationLevelId = optional, institution = "X", programName = "Y" });
        var cleared = await client.DeleteAsync($"/api/form/{applicationId}/education/{optional}");

        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);

        var rows = await QuerySingleAsync<int>(
            "SELECT count(*) FROM education WHERE application_id = @applicationId",
            new { applicationId });
        Assert.Equal(0, rows);
    }

    [Fact]
    public async Task A_job_page_is_saved_and_re_saving_the_same_slot_overwrites_it()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        await SaveJobAsync(client, applicationId, 1, ValidJob());
        await SaveJobAsync(client, applicationId, 1, ValidJob() with { CompanyName = "Nombre corregido" });

        var jobs = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");

        var job = Assert.Single(jobs!.Jobs);
        Assert.Equal("Nombre corregido", job.CompanyName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task A_history_holds_at_most_five_jobs(int slot)
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        var response = await client.PutAsJsonAsync($"/api/form/{applicationId}/jobs/{slot}", ValidJob());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------------------------------------------------------------- TORC and dates

    [Fact]
    public async Task A_job_without_a_way_to_reach_the_supervisor_is_refused()
    {
        // TORC is the whole method: the candidate knows these people will be called, and that
        // is what keeps the answers honest.
        var (client, applicationId, _) = await SeedCandidateAsync();

        var response = await client.PutAsJsonAsync($"/api/form/{applicationId}/jobs/1",
            ValidJob() with { SupervisorPhone = null, SupervisorEmail = null });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_job_still_held_cannot_carry_an_end_date()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        var response = await client.PutAsJsonAsync($"/api/form/{applicationId}/jobs/1",
            ValidJob() with { LeavingReasonCode = "N", EndDate = new DateOnly(2024, 1, 1) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_job_that_ended_needs_an_end_date()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        var response = await client.PutAsJsonAsync($"/api/form/{applicationId}/jobs/1",
            ValidJob() with { LeavingReasonCode = "A", EndDate = null });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_end_date_before_the_start_is_refused()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        var response = await client.PutAsJsonAsync($"/api/form/{applicationId}/jobs/1",
            ValidJob() with { StartDate = new DateOnly(2022, 1, 1), EndDate = new DateOnly(2020, 1, 1) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_future_date_is_refused_by_the_database_even_if_the_dto_lets_it_through()
    {
        // The DTO does not check the calendar, so this exercises the SQL guard on its own.
        var (client, applicationId, _) = await SeedCandidateAsync();
        var candidateId = await CandidateIdAsync(applicationId);

        var code = await QuerySingleAsync<int?>(
            @"SELECT code FROM fn_form_save_job(@applicationId, @candidateId, 1::smallint, 'ACME',
                'Analista', '2030-01-01'::date, '2031-01-01'::date, 5000, 'A', '5',
                'Jefe', 'Gerente', '5555-5555', NULL)",
            new { applicationId, candidateId });

        Assert.Equal(ErrorCode.InvalidDates, code);
    }

    // ---------------------------------------------------------------- submit

    [Fact]
    public async Task Partial_saves_do_not_apply_the_rules_that_only_the_submission_enforces()
    {
        // Otherwise the candidate could never advance past a page with incomplete data.
        var (client, applicationId, _) = await SeedCandidateAsync();

        await SaveJobAsync(client, applicationId, 1, ValidJob());

        // No education, no consent — the page save is happy, the submission is not.
        var submit = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, submit.StatusCode);
    }

    [Fact]
    public async Task The_review_lists_what_still_blocks_the_submission()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        var review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");

        Assert.False(review!.CanSubmit);
        Assert.Equal(4, review.Blockers.Length);   // no jobs, required level missing, no consent, no terms
    }

    [Fact]
    public async Task A_complete_form_is_submitted_and_freezes()
    {
        var (client, applicationId, _) = await CompleteFormAsync();

        var submit = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.OK, submit.StatusCode);

        var state = await QuerySingleAsync<(DateTime? Submitted, string Status)>(
            @"SELECT a.submitted_at, s.code FROM application a
                JOIN application_status s ON s.id = a.status_id WHERE a.id = @applicationId",
            new { applicationId });

        Assert.NotNull(state.Submitted);
        Assert.Equal("COMPLETED", state.Status);

        // The door only opens one way.
        var afterwards = await client.PutAsJsonAsync($"/api/form/{applicationId}/jobs/2", ValidJob());
        Assert.Equal(HttpStatusCode.Conflict, afterwards.StatusCode);

        var problem = await afterwards.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.ApplicationFrozen, problem!.ErrorCode);
    }

    [Fact]
    public async Task Submitting_twice_is_refused_rather_than_recomputed()
    {
        var (client, applicationId, _) = await CompleteFormAsync();

        await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        var second = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var flags = await QuerySingleAsync<int>(
            "SELECT count(*) FROM application_flag WHERE application_id = @applicationId",
            new { applicationId });
        Assert.Equal(0, flags);   // a single continuous job produces nothing to flag
    }

    [Fact]
    public async Task The_submission_stores_the_gap_it_found()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        await SaveJobAsync(client, applicationId, 1,
            ValidJob() with { StartDate = new DateOnly(2018, 1, 1), EndDate = new DateOnly(2020, 1, 1) });
        await SaveJobAsync(client, applicationId, 2,
            ValidJob() with { StartDate = new DateOnly(2021, 6, 1), EndDate = new DateOnly(2023, 1, 1) });

        await FinishRequirementsAsync(client, applicationId);
        var submit = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.OK, submit.StatusCode);

        var flag = await QuerySingleAsync<(string Code, string Detail)>(
            @"SELECT ft.code, f.detail FROM application_flag f
                JOIN flag_type ft ON ft.id = f.flag_type_id
               WHERE f.application_id = @applicationId", new { applicationId });

        Assert.Equal(FlagCode.EmploymentGap, flag.Code);
        Assert.Contains("17 months", flag.Detail);
    }

    [Fact]
    public async Task A_submitted_form_stays_readable_but_not_writable()
    {
        var (client, applicationId, _) = await CompleteFormAsync();
        await client.PostAsync($"/api/form/{applicationId}/submit", content: null);

        var review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotEmpty(review!.Jobs);

        var listed = await client.GetFromJsonAsync<MyApplicationBody[]>("/api/form/applications");
        Assert.False(listed!.Single(a => a.ApplicationId == applicationId).Writable);
    }

    [Fact]
    public async Task A_candidate_with_two_processes_writes_only_in_the_open_one()
    {
        var staff  = await StaffClientAsync();
        var first  = await SeedVacancyAsync(staff);
        var second = await SeedVacancyAsync(staff);
        var dpi    = NewDpi();

        var one = await EnrolAsync(staff, dpi, first);
        var two = await EnrolAsync(staff, dpi, second);
        var client = await CandidateClientAsync(one.CandidateId);

        await CompleteInPlaceAsync(client, one.ApplicationId);
        await client.PostAsync($"/api/form/{one.ApplicationId}/submit", content: null);

        var closed = await client.PutAsJsonAsync($"/api/form/{one.ApplicationId}/jobs/2", ValidJob());
        var open   = await client.PutAsJsonAsync($"/api/form/{two.ApplicationId}/jobs/1", ValidJob());

        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
    }

    [Fact]
    public async Task Two_simultaneous_submits_leave_one_submission_and_one_set_of_flags()
    {
        // Both used to pass: the guard read submitted_at without a lock and the stamp did not
        // re-check it, so the candidate's file ended up with duplicated inconsistencies —
        // a false signal inside a hiring decision.
        var (client, applicationId, _) = await SeedCandidateAsync();

        await SaveJobAsync(client, applicationId, 1,
            ValidJob() with { StartDate = new DateOnly(2018, 1, 1), EndDate = new DateOnly(2020, 1, 1) });
        await SaveJobAsync(client, applicationId, 2,
            ValidJob() with { StartDate = new DateOnly(2021, 6, 1), EndDate = new DateOnly(2023, 1, 1) });
        await FinishRequirementsAsync(client, applicationId);

        var both = await Task.WhenAll(
            client.PostAsync($"/api/form/{applicationId}/submit", content: null),
            client.PostAsync($"/api/form/{applicationId}/submit", content: null));

        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        var flags = await QuerySingleAsync<int>(
            "SELECT count(*) FROM application_flag WHERE application_id = @applicationId",
            new { applicationId });
        Assert.Equal(1, flags);
    }

    [Fact]
    public async Task A_closed_vacancy_stops_the_candidate_writing_and_submitting()
    {
        // The write filter is documented as including vacancy.open; it did not, so a candidate
        // kept editing salaries and could still submit into a process already closed.
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, ValidJob());
        await FinishRequirementsAsync(client, applicationId);

        await ExecuteAsync(
            @"UPDATE vacancy SET open = false WHERE id =
                  (SELECT vacancy_id FROM application WHERE id = @applicationId)",
            new { applicationId });

        var write  = await client.PutAsJsonAsync($"/api/form/{applicationId}/jobs/2", ValidJob());
        var submit = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);

        Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, submit.StatusCode);

        var listed = await client.GetFromJsonAsync<MyApplicationBody[]>("/api/form/applications");
        Assert.False(listed!.Single(a => a.ApplicationId == applicationId).Writable);
    }

    [Fact]
    public async Task A_soft_deleted_application_stops_returning_the_history()
    {
        // The lists filtered on ownership but not on active, so a logically deleted application
        // still handed back salaries and ex-supervisor contacts.
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, ValidJob());

        await ExecuteAsync("UPDATE application SET active = false WHERE id = @applicationId",
                           new { applicationId });

        var response = await client.GetAsync($"/api/form/{applicationId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------------------------------------------------------------- guards behind the DTO

    [Theory]
    [InlineData(null, null, "Jefe", "Gerente")]      // no contact at all
    [InlineData("5555", null, "", "Gerente")]        // no name
    [InlineData("5555", null, "Jefe", "")]           // no title
    public async Task The_TORC_guard_holds_on_its_own(
        string? phone, string? email, string name, string title)
    {
        // The DTO catches these first over HTTP, so the SQL branch had no coverage: relaxing
        // the DTO would have opened the path with nothing turning red.
        var (_, applicationId, candidateId) = await SeedCandidateAsync();

        var code = await QuerySingleAsync<int?>(
            @"SELECT code FROM fn_form_save_job(@applicationId, @candidateId, 1::smallint, 'ACME',
                'Analista', '2020-01-01'::date, '2022-01-01'::date, 5000, 'A', '5',
                @name, @title, @phone, @email)",
            new { applicationId, candidateId, name, title, phone, email });

        Assert.Equal(ErrorCode.BusinessRule, code);
    }

    [Theory]
    [InlineData("2022-01-01", "2020-01-01", "A")]    // ends before it starts
    [InlineData("2020-01-01", "2022-01-01", "N")]    // still employed, yet has an end date
    [InlineData("2020-01-01", null,         "A")]    // ended, yet has no end date
    public async Task The_date_guards_hold_on_their_own(string start, string? end, string reason)
    {
        var (_, applicationId, candidateId) = await SeedCandidateAsync();

        var code = await QuerySingleAsync<int?>(
            @"SELECT code FROM fn_form_save_job(@applicationId, @candidateId, 1::smallint, 'ACME',
                'Analista', @start::date, @end::date, 5000, @reason::char(1), '5',
                'Jefe', 'Gerente', '5555-5555', NULL)",
            new { applicationId, candidateId, start, end, reason });

        Assert.Equal(ErrorCode.InvalidDates, code);
    }

    // ---------------------------------------------------------------- remaining coverage

    [Fact]
    public async Task A_job_is_deleted_from_the_history()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, ValidJob());

        var deleted = await client.DeleteAsync($"/api/form/{applicationId}/jobs/1");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);

        var review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.Empty(review!.Jobs);

        // Deleting again is not an error: the slot is already empty either way.
        var again = await client.DeleteAsync($"/api/form/{applicationId}/jobs/1");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Fact]
    public async Task Accepting_the_consent_twice_is_harmless()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        var first  = await client.PostAsync($"/api/form/{applicationId}/consent", content: null);
        var second = await client.PostAsync($"/api/form/{applicationId}/consent", content: null);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.True(review!.ConsentGiven);
    }

    [Fact]
    public async Task An_invalid_education_payload_is_rejected()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();

        var response = await client.PutAsJsonAsync($"/api/form/{applicationId}/education",
            new { educationLevelId = 0, institution = "", programName = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Clearing_education_is_refused_for_anonymous_and_staff_callers()
    {
        var anonymous = await _fixture.CreateAnonymousClient().DeleteAsync("/api/form/1/education/1");
        var recruiter = await _fixture.CreateClientFor(RoleCode.Recruiter)
            .DeleteAsync("/api/form/1/education/1");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, recruiter.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private static SaveJobBody ValidJob() => new(
        "ACME", "Analista", new DateOnly(2020, 1, 1), new DateOnly(2022, 1, 1),
        5000m, "A", "5", "Jefe Anterior", "Gerente de Área", "5555-5555", null);

    private static string NewDpi() => NewValidDpi();

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);

        if (method is "PUT" or "POST")
            request.Content = JsonContent.Create(new
            {
                educationLevelId = 1, institution = "x", programName = "y",
                companyName = "x", positionName = "y", startDate = "2020-01-01",
                endDate = "2021-01-01", monthlySalary = 100, leavingReasonCode = "A",
                supervisorRatingCode = "5", supervisorName = "n", supervisorTitle = "t",
                supervisorPhone = "5555"
            });

        return client.SendAsync(request);
    }

    private async Task<(HttpClient Client, int ApplicationId, int CandidateId)> SeedCandidateAsync()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var enrolled  = await EnrolAsync(staff, NewDpi(), vacancyId);
        var client    = await CandidateClientAsync(enrolled.CandidateId);

        return (client, enrolled.ApplicationId, enrolled.CandidateId);
    }

    private async Task<(HttpClient, int, int)> CompleteFormAsync()
    {
        var seeded = await SeedCandidateAsync();
        await CompleteInPlaceAsync(seeded.Client, seeded.ApplicationId);
        return seeded;
    }

    private async Task CompleteInPlaceAsync(HttpClient client, int applicationId)
    {
        await SaveJobAsync(client, applicationId, 1, ValidJob());
        await FinishRequirementsAsync(client, applicationId);
    }

    private async Task FinishRequirementsAsync(HttpClient client, int applicationId)
    {
        var education = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId = await RequiredLevelIdAsync(),
            institution = "USAC", programName = "Perito Contador"
        });
        Assert.Equal(HttpStatusCode.OK, education.StatusCode);

        var consent = await client.PostAsync($"/api/form/{applicationId}/consent", content: null);
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
    }

    /// <summary>
    /// Asserts the save landed. A helper that ignores the response lets a 500 travel silently
    /// until some later assertion trips over the missing row, blaming the wrong line.
    /// </summary>
    private static async Task SaveJobAsync(
        HttpClient client, int applicationId, int slot, SaveJobBody job)
    {
        var response = await client.PutAsJsonAsync($"/api/form/{applicationId}/jobs/{slot}", job);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<HttpClient> CandidateClientAsync(int candidateId)
    {
        var appUserId = await QuerySingleAsync<int>(
            "SELECT app_user_id FROM candidate WHERE id = @candidateId", new { candidateId });

        return _fixture.CreateClientFor(RoleCode.Candidate, appUserId);
    }

    private async Task<int> CandidateIdAsync(int applicationId) =>
        await QuerySingleAsync<int>(
            "SELECT candidate_id FROM application WHERE id = @applicationId", new { applicationId });

    private async Task<short> RequiredLevelIdAsync() =>
        await QuerySingleAsync<short>("SELECT id FROM education_level WHERE required LIMIT 1");

    private async Task<int> SeedVacancyAsync(HttpClient staff)
    {
        var client = await staff.PostAsJsonAsync("/api/client",
            new { name = $"Cliente {Guid.NewGuid():N}"[..24] });
        var clientId = (await client.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var templateId = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await QuerySingleAsync<int>(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id)
              SELECT 'Rec', @email, 'x', r.id FROM role r WHERE r.code = 'RECRUITER'
              RETURNING id", new { email = $"rec-{Guid.NewGuid():N}@example.com" });

        var vacancy = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Gerente", positionTemplateId = templateId, recruiterId
        });

        return (await vacancy.Content.ReadFromJsonAsync<CreatedBody>())!.Id;
    }

    private static async Task<EnrolBody> EnrolAsync(HttpClient staff, string dpi, int vacancyId)
    {
        var response = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = dpi, fullName = "Ana López",
            email = $"cand-{Guid.NewGuid():N}@example.com", vacancyId
        });

        return (await response.Content.ReadFromJsonAsync<EnrolBody>())!;
    }



    [Fact]
    public async Task Candidate_can_save_and_retrieve_salary_expectation()
    {
        var (candidate, applicationId, _) = await SeedCandidateAsync();

        var saveResponse = await candidate.PutAsJsonAsync(
            $"/api/form/{applicationId}/salary-expectation",
            new { salaryExpectation = 18500.00m });
        Assert.Equal(HttpStatusCode.OK, saveResponse.StatusCode);

        var review = await candidate.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(review);
        Assert.Equal(18500.00m, review.SalaryExpectation);

        var stored = await QuerySingleAsync<decimal?>(
            "SELECT salary_expectation FROM application WHERE id = @applicationId",
            new { applicationId });
        Assert.Equal(18500.00m, stored);
    }

    [Fact]
    public async Task Candidate_can_clear_salary_expectation_with_null()
    {
        var (candidate, applicationId, _) = await SeedCandidateAsync();

        await candidate.PutAsJsonAsync(
            $"/api/form/{applicationId}/salary-expectation",
            new { salaryExpectation = 18500.00m });

        var clearResponse = await candidate.PutAsJsonAsync(
            $"/api/form/{applicationId}/salary-expectation",
            new { salaryExpectation = (decimal?)null });
        Assert.Equal(HttpStatusCode.OK, clearResponse.StatusCode);

        var review = await candidate.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(review);
        Assert.Null(review.SalaryExpectation);
    }

    [Fact]
    public async Task Negative_salary_expectation_is_rejected()
    {
        var (candidate, applicationId, _) = await SeedCandidateAsync();

        var response = await candidate.PutAsJsonAsync(
            $"/api/form/{applicationId}/salary-expectation",
            new { salaryExpectation = -500m });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------------------------------------------------------------- photo tests

    private static byte[] CreateValidJpegBytes(int width = 800, int height = 800, bool withExif = true)
    {
        using var image = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(width, height);
        if (withExif)
        {
            var profile = new SixLabors.ImageSharp.Metadata.Profiles.Exif.ExifProfile();
            profile.SetValue(SixLabors.ImageSharp.Metadata.Profiles.Exif.ExifTag.Software, "Phone Camera Simulator");
            profile.SetValue(SixLabors.ImageSharp.Metadata.Profiles.Exif.ExifTag.GPSLatitude, new SixLabors.ImageSharp.Rational[] { new(14, 1), new(38, 1), new(0, 1) });
            image.Metadata.ExifProfile = profile;
        }
        using var ms = new MemoryStream();
        image.SaveAsJpeg(ms);
        return ms.ToArray();
    }

    private static byte[] CreateValidPngBytes(int width = 400, int height = 400)
    {
        using var image = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(width, height);
        using var ms = new MemoryStream();
        image.SaveAsPng(ms);
        return ms.ToArray();
    }

    private static MultipartFormDataContent CreatePhotoContent(byte[] bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        form.Add(fileContent, "file", fileName);
        return form;
    }

    [Fact]
    public async Task Photo_upload_saves_resizes_strips_exif_and_serves_anonymously_via_token()
    {
        var (candidate, applicationId, candidateId) = await SeedCandidateAsync();

        // 1. Initially no photo
        var initialReview = await candidate.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(initialReview);
        Assert.False(initialReview.HasPhoto);
        Assert.Null(initialReview.PhotoUrl);

        // 2. Upload 800x800 JPEG with EXIF tags
        var rawJpegWithExif = CreateValidJpegBytes(width: 800, height: 800, withExif: true);
        using var jpegContent = CreatePhotoContent(rawJpegWithExif, "portrait.jpg", "image/jpeg");
        var jpegUploadResponse = await candidate.PutAsync($"/api/form/{applicationId}/photo", jpegContent);
        Assert.Equal(HttpStatusCode.OK, jpegUploadResponse.StatusCode);

        // Review reflects photo and carries signed photo URL
        var reviewAfterJpeg = await candidate.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(reviewAfterJpeg);
        Assert.True(reviewAfterJpeg.HasPhoto);
        Assert.NotNull(reviewAfterJpeg.PhotoUrl);
        Assert.Contains($"/api/form/{applicationId}/photo?token=", reviewAfterJpeg.PhotoUrl);

        // 3. Browser-style anonymous request: NO Authorization header, using only ?token=...
        var anonymousClient = _fixture.CreateAnonymousClient();
        var anonPhotoResponse = await anonymousClient.GetAsync(reviewAfterJpeg.PhotoUrl);
        Assert.Equal(HttpStatusCode.OK, anonPhotoResponse.StatusCode);
        Assert.Equal("image/jpeg", anonPhotoResponse.Content.Headers.ContentType?.MediaType);

        // Verify the saved image was resized (<= 600px) and EXIF GPS/camera tags were stripped
        var downloadedBytes = await anonPhotoResponse.Content.ReadAsByteArrayAsync();
        using (var loadedImage = SixLabors.ImageSharp.Image.Load(downloadedBytes))
        {
            Assert.True(loadedImage.Width <= 600);
            Assert.True(loadedImage.Height <= 600);
            Assert.True(loadedImage.Metadata.ExifProfile is null || loadedImage.Metadata.ExifProfile.Values.Count == 0);
        }

        // 4. Anonymous request WITHOUT token is rejected with 401
        var anonWithoutTokenResponse = await anonymousClient.GetAsync($"/api/form/{applicationId}/photo");
        Assert.Equal(HttpStatusCode.Unauthorized, anonWithoutTokenResponse.StatusCode);

        // 5. Anonymous request with invalid/tampered token is rejected with 401
        var anonInvalidTokenResponse = await anonymousClient.GetAsync($"/api/form/{applicationId}/photo?token=invalid_token");
        Assert.Equal(HttpStatusCode.Unauthorized, anonInvalidTokenResponse.StatusCode);

        // 6. Staff can fetch photo by candidate id with Bearer auth
        var recruiter = _fixture.CreateClientFor(RoleCode.Recruiter);
        var staffPhotoResponse = await recruiter.GetAsync($"/api/candidate/{candidateId}/photo");
        Assert.Equal(HttpStatusCode.OK, staffPhotoResponse.StatusCode);
        Assert.Equal("image/jpeg", staffPhotoResponse.Content.Headers.ContentType?.MediaType);

        // 7. Candidate details endpoint carries PhotoUrl with candidate token
        var candidateDetail = await recruiter.GetFromJsonAsync<CandidateBody>($"/api/candidate/{candidateId}");
        Assert.NotNull(candidateDetail);
        Assert.NotNull(candidateDetail.PhotoUrl);
        Assert.Contains($"/api/candidate/{candidateId}/photo?token=", candidateDetail.PhotoUrl);

        // Anonymous client can load candidate photo via candidate token without Authorization header
        var anonCandidatePhotoResponse = await anonymousClient.GetAsync(candidateDetail.PhotoUrl);
        Assert.Equal(HttpStatusCode.OK, anonCandidatePhotoResponse.StatusCode);
        Assert.Equal("image/jpeg", anonCandidatePhotoResponse.Content.Headers.ContentType?.MediaType);

        // 8. Replace with PNG -> re-encoded to JPEG without EXIF
        var rawPng = CreateValidPngBytes(400, 400);
        using var pngContent = CreatePhotoContent(rawPng, "new_portrait.png", "image/png");
        var pngUploadResponse = await candidate.PutAsync($"/api/form/{applicationId}/photo", pngContent);
        Assert.Equal(HttpStatusCode.OK, pngUploadResponse.StatusCode);

        var getPngResponse = await candidate.GetAsync($"/api/form/{applicationId}/photo");
        Assert.Equal(HttpStatusCode.OK, getPngResponse.StatusCode);
        Assert.Equal("image/jpeg", getPngResponse.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Photo_upload_rejects_corrupt_files_or_invalid_magic_bytes()
    {
        var (candidate, applicationId, _) = await SeedCandidateAsync();

        // Text file renamed as .jpg (invalid magic bytes)
        byte[] fakeBytes = "This is not an image"u8.ToArray();
        using var fakeContent = CreatePhotoContent(fakeBytes, "fake.jpg", "image/jpeg");

        var response = await candidate.PutAsync($"/api/form/{applicationId}/photo", fakeContent);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        // Empty file
        using var emptyContent = CreatePhotoContent([], "empty.jpg", "image/jpeg");
        var emptyResponse = await candidate.PutAsync($"/api/form/{applicationId}/photo", emptyContent);
        Assert.Equal(HttpStatusCode.BadRequest, emptyResponse.StatusCode);
    }

    [Fact]
    public async Task Photo_delete_removes_stored_photo()
    {
        var (candidate, applicationId, candidateId) = await SeedCandidateAsync();

        var jpegBytes = CreateValidJpegBytes(200, 200);
        using var jpegContent = CreatePhotoContent(jpegBytes, "portrait.jpg", "image/jpeg");
        await candidate.PutAsync($"/api/form/{applicationId}/photo", jpegContent);

        // Delete photo
        var deleteResponse = await candidate.DeleteAsync($"/api/form/{applicationId}/photo");
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);

        // Review reflects no photo
        var review = await candidate.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(review);
        Assert.False(review.HasPhoto);

        // Subsequent get returns 404
        var getResponse = await candidate.GetAsync($"/api/form/{applicationId}/photo");
        Assert.Equal(HttpStatusCode.NotFound, getResponse.StatusCode);

        var recruiter = _fixture.CreateClientFor(RoleCode.Recruiter);
        var staffGetResponse = await recruiter.GetAsync($"/api/candidate/{candidateId}/photo");
        Assert.Equal(HttpStatusCode.NotFound, staffGetResponse.StatusCode);
    }

    [Fact]
    public async Task Foreign_candidate_photo_access_returns_not_found()
    {
        var (mine, _, _)       = await SeedCandidateAsync();
        var (_, theirApp, _)   = await SeedCandidateAsync();

        var response = await mine.GetAsync($"/api/form/{theirApp}/photo");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Current_terms_returns_version_1_0_with_placeholders()
    {
        var (client, _, _) = await SeedCandidateAsync();

        var terms = await client.GetFromJsonAsync<TermsBody>("/api/form/terms/current");
        Assert.NotNull(terms);
        Assert.Contains("1.", terms.Version);
        Assert.Equal("Términos, condiciones y aviso de privacidad", terms.Title);
        Assert.Contains("[PLAZO]", terms.Body);
        Assert.Contains("[CORREO DE CONTACTO]", terms.Body);
    }

    [Fact]
    public async Task Application_cannot_be_submitted_without_terms_and_consent()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, ValidJob());
        var education = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId = await RequiredLevelIdAsync(),
            institution = "USAC", programName = "Perito Contador"
        });
        Assert.Equal(HttpStatusCode.OK, education.StatusCode);

        // Before accepting consent & terms, review shows blockers and submit returns 422
        var reviewBefore = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(reviewBefore);
        Assert.False(reviewBefore.ConsentGiven);
        Assert.False(reviewBefore.TermsAccepted);
        Assert.False(reviewBefore.CanSubmit);
        Assert.Contains(reviewBefore.Blockers, b => b.Contains("consent") || b.Contains("terms"));

        var submitResponse = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, submitResponse.StatusCode);

        // Accepting consent and terms clears blockers and allows submission
        var consent = await client.PostAsync($"/api/form/{applicationId}/consent", content: null);
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);

        var reviewAfter = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(reviewAfter);
        Assert.True(reviewAfter.ConsentGiven);
        Assert.True(reviewAfter.TermsAccepted);
        Assert.NotNull(reviewAfter.TermsVersion);
        Assert.True(reviewAfter.CanSubmit);

        var submitSuccess = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.OK, submitSuccess.StatusCode);
    }

    [Fact]
    public async Task Publishing_new_terms_version_does_not_alter_accepted_terms_of_past_applications()
    {
        var (client, applicationId, _) = await CompleteFormAsync();

        var initialReview = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(initialReview);
        Assert.True(initialReview.TermsAccepted);
        var initialVersion = initialReview.TermsVersion;

        try
        {
            var newVersion = $"99.{Guid.NewGuid():N}"[..6];
            await ExecuteAsync(
                @"INSERT INTO terms_version (version, title, body, active)
                  VALUES (@newVersion, 'Términos Futuros', 'Texto actualizado', true)",
                new { newVersion });

            // Past application must still record having accepted its original version
            var postUpdateReview = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
            Assert.NotNull(postUpdateReview);
            Assert.True(postUpdateReview.TermsAccepted);
            Assert.Equal(initialVersion, postUpdateReview.TermsVersion);
        }
        finally
        {
            await ExecuteAsync("DELETE FROM terms_version WHERE version NOT IN ('1.0')");
        }
    }

    private sealed record SaveJobBody(
        string CompanyName, string PositionName, DateOnly StartDate, DateOnly? EndDate,
        decimal MonthlySalary, string LeavingReasonCode, string SupervisorRatingCode,
        string SupervisorName, string SupervisorTitle, string? SupervisorPhone, string? SupervisorEmail);

    private sealed record MyApplicationBody(int ApplicationId, string PositionName, bool Writable);
    private sealed record EducationBody(int? Id, short EducationLevelId, string LevelName,
                                        bool Required, string? Institution);
    private sealed record JobBody(int Id, short SortOrder, string CompanyName);
    private sealed record ReviewBody(EducationBody[] Education, JobBody[] Jobs,
                                     decimal? SalaryExpectation, bool HasPhoto, string? PhotoUrl,
                                     bool ConsentGiven, bool TermsAccepted, string? TermsVersion,
                                     string[] Blockers, bool CanSubmit);
    private sealed record CandidateBody(int Id, string FullName, string Email, string? PhotoUrl);
    private sealed record TermsBody(short Id, string Version, string Title, string Body, DateTime PublishedAt);
    private sealed record EnrolBody(int CandidateId, int ApplicationId, bool CredentialsSent);
    private sealed record CreatedBody(int Id, string Message);
}
