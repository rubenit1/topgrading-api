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

        // Derived from the catalogue, not hardcoded: the point of the test is "every level is
        // listed", and a literal would just have to be edited each time a level is added.
        var levelCount = await QuerySingleAsync<int>("SELECT count(*) FROM education_level WHERE active");
        Assert.Equal(levelCount, review!.Education.Length);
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

    // ---------------------------------------------------------------- overlapping jobs
    // The owner's rule: "si ingreso un trabajo de junio 2024 a junio 2026 y después otro de agosto
    // 2025 a 2026, que no me deje". Month precision; sharing the month of the change is allowed.

    private static SaveJobBody JobBetween(int fromYear, int fromMonth, int? toYear, int? toMonth) =>
        ValidJob() with
        {
            StartDate         = new DateOnly(fromYear, fromMonth, 1),
            EndDate           = toYear is { } y ? new DateOnly(y, toMonth!.Value, 1) : null,
            LeavingReasonCode = toYear is null ? "N" : "A",
        };

    private static async Task AssertOverlapRefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.JobDatesOverlap, problem!.ErrorCode);
    }

    [Fact]
    public async Task A_second_job_inside_the_dates_of_the_first_is_refused_and_not_stored()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, JobBetween(2024, 6, 2026, 6));

        var response = await client.PutAsJsonAsync(
            $"/api/form/{applicationId}/jobs/2", JobBetween(2025, 8, 2026, 8));

        await AssertOverlapRefusedAsync(response);

        var stored = await QuerySingleAsync<int>(
            "SELECT count(*) FROM job WHERE application_id = @applicationId", new { applicationId });
        Assert.Equal(1, stored);
    }

    [Fact]
    public async Task Leaving_one_job_and_starting_the_next_in_the_same_month_is_allowed()
    {
        // Nobody changes employers on the first of the month: ending in June and starting in
        // June is the ordinary case, not two jobs at once.
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, JobBetween(2024, 6, 2026, 6));

        await SaveJobAsync(client, applicationId, 2, JobBetween(2026, 6, null, null));
    }

    [Fact]
    public async Task A_job_still_held_runs_to_today_and_collides_with_a_later_one()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, JobBetween(2024, 6, null, null));

        // Ended long ago, before the open job started: fine.
        await SaveJobAsync(client, applicationId, 2, JobBetween(2020, 1, 2024, 6));

        // Inside the stretch the open job still covers: refused.
        var later = await client.PutAsJsonAsync(
            $"/api/form/{applicationId}/jobs/3", JobBetween(2025, 8, 2026, 2));
        await AssertOverlapRefusedAsync(later);

        // Two jobs still held at once: refused, even when the second began this very month.
        // "This month" is the database's, not this machine's: in another time zone, near midnight
        // on the last day, the two disagree and the save would fail as a future date instead.
        var thisMonth = await QuerySingleAsync<DateOnly>(
            "SELECT (now() AT TIME ZONE 'America/Guatemala')::date");
        var current = await client.PutAsJsonAsync(
            $"/api/form/{applicationId}/jobs/3", JobBetween(thisMonth.Year, thisMonth.Month, null, null));
        await AssertOverlapRefusedAsync(current);
    }

    [Theory]
    // A job still held covers the whole current month, on its first day and on its last.
    // With "today" as its end, a job started and ended this month slipped past it on the 1st.
    [InlineData("2024-06-01", null,         "2026-10-01", "2026-10-01", "2026-10-01", true)]
    [InlineData("2024-06-01", null,         "2026-10-01", "2026-10-01", "2026-10-31", true)]
    // Two jobs still held, the second begun this month.
    [InlineData("2024-06-01", null,         "2026-10-01", null,         "2026-10-01", true)]
    // The open job begun the month the other ended: the shared month is allowed.
    [InlineData("2026-10-01", null,         "2024-06-01", "2026-10-01", "2026-10-01", false)]
    [InlineData("2026-10-01", null,         "2024-06-01", "2026-10-01", "2026-10-31", false)]
    // The owner's case, and the shared month between two jobs that ended.
    [InlineData("2024-06-01", "2026-06-01", "2025-08-01", "2026-08-01", "2026-10-19", true)]
    [InlineData("2024-06-01", "2026-06-01", "2026-06-01", "2026-08-01", "2026-10-19", false)]
    // Rows saved before the dates were normalised can carry a day other than the 1st.
    [InlineData("2024-06-15", "2026-06-20", "2026-06-01", null,         "2026-10-19", false)]
    [InlineData("2026-06-01", null,         "2024-06-15", "2026-06-20", "2026-10-19", false)]
    public async Task The_overlap_rule_works_by_month_on_any_day_of_the_month(
        string aStart, string? aEnd, string bStart, string? bEnd, string today, bool expected)
    {
        var overlap = await QuerySingleAsync<bool>(
            "SELECT fn_form_jobs_overlap(@aStart::date, @aEnd::date, @bStart::date, @bEnd::date, @today::date)",
            new { aStart, aEnd, bStart, bEnd, today });

        Assert.Equal(expected, overlap);
    }

    [Theory]
    // At 03:00 UTC on 1 November it is still the evening of 31 October in Guatemala: the server
    // clock must not open a new month the candidate's phone has not reached yet.
    [InlineData("2026-11-01T03:00:00Z", "2026-10-31")]
    [InlineData("2026-11-01T05:59:00Z", "2026-10-31")]
    [InlineData("2026-11-01T06:00:00Z", "2026-11-01")]
    public async Task Today_for_the_overlap_rule_is_the_date_in_Guatemala(string utc, string expected)
    {
        var today = await QuerySingleAsync<DateOnly>(
            "SELECT fn_form_business_today(@utc::timestamptz)", new { utc });

        Assert.Equal(DateOnly.Parse(expected), today);
    }

    [Fact]
    public async Task A_job_that_wraps_around_a_saved_one_is_refused()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, JobBetween(2022, 1, 2024, 1));

        var wide = await client.PutAsJsonAsync(
            $"/api/form/{applicationId}/jobs/2", JobBetween(2020, 1, 2025, 1));

        await AssertOverlapRefusedAsync(wide);
    }

    [Fact]
    public async Task Correcting_a_saved_job_is_not_compared_with_itself_but_still_with_the_rest()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, JobBetween(2018, 1, 2020, 1));
        await SaveJobAsync(client, applicationId, 2, JobBetween(2020, 1, 2023, 1));

        // Same slot, same dates, another company name: its own old row is not a collision.
        await SaveJobAsync(client, applicationId, 2,
            JobBetween(2020, 1, 2023, 1) with { CompanyName = "Nombre corregido" });
        // Same slot, wider dates that still touch only its own old row: fine.
        await SaveJobAsync(client, applicationId, 2, JobBetween(2020, 1, 2023, 6));

        // Moving job 1 into the dates of job 2 is refused, and job 1 keeps what it had.
        var moved = await client.PutAsJsonAsync(
            $"/api/form/{applicationId}/jobs/1", JobBetween(2018, 1, 2021, 1));
        await AssertOverlapRefusedAsync(moved);

        var end = await QuerySingleAsync<DateOnly>(
            "SELECT end_date FROM job WHERE application_id = @applicationId AND sort_order = 1",
            new { applicationId });
        Assert.Equal(new DateOnly(2020, 1, 1), end);
    }

    [Fact]
    public async Task An_overlap_saved_before_the_rule_lets_the_candidate_walk_through_but_not_submit()
    {
        // Histories saved before the rule are not touched: the rows stay as they were. The wizard
        // leaves each job page only by saving it, so an untouched job must still save, or the
        // candidate is stuck on job 1 and never reaches job 2 to fix it. The submit is what waits
        // until one of the two is corrected.
        var (client, applicationId, _) = await SeedCandidateAsync();
        await FinishRequirementsAsync(client, applicationId);

        await ExecuteAsync(
            """
            INSERT INTO job (application_id, sort_order, company_name, position_name, start_date,
                             end_date, monthly_salary, leaving_reason_code, supervisor_rating_code,
                             supervisor_name, supervisor_title, supervisor_phone)
            VALUES (@applicationId, 1, 'Banco X', 'Analista', '2024-06-01', '2026-06-01', 5000, 'A', '5',
                    'Jefe', 'Gerente', '5555-5555'),
                   (@applicationId, 2, 'Tienda Y', 'Cajero', '2025-08-01', '2026-08-01', 4000, 'A', '4',
                    'Jefa', 'Supervisora', '5555-5556')
            """,
            new { applicationId });

        var review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.False(review!.CanSubmit);
        var blocker = Assert.Single(review.Blockers);
        Assert.Contains("«Analista en Banco X» y «Cajero en Tienda Y» se superponen", blocker);

        // Job 1, dates untouched (another field corrected): saved, the wizard moves on.
        await SaveJobAsync(client, applicationId, 1,
            JobBetween(2024, 6, 2026, 6) with { CompanyName = "Banco X" });
        // Job 2, dates untouched: saved too.
        await SaveJobAsync(client, applicationId, 2, JobBetween(2025, 8, 2026, 8));

        // Still pending, and the submit refuses.
        review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.Single(review!.Blockers);
        var submit = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, submit.StatusCode);

        // Job 2 moved, but still inside job 1: refused, the dates changed and get checked.
        var stillInside = await client.PutAsJsonAsync(
            $"/api/form/{applicationId}/jobs/2", JobBetween(2025, 9, 2026, 8));
        await AssertOverlapRefusedAsync(stillInside);

        // Corrected to start the month job 1 ended: saved, nothing pending, the form goes.
        await SaveJobAsync(client, applicationId, 2, JobBetween(2026, 6, 2026, 8));

        review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.Empty(review!.Blockers);
        var sent = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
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
        Assert.Equal(5, review.Blockers.Length);   // no jobs, required level missing, salary expectation, no consent, no terms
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
        // El detalle es el texto que la reclutadora lee en el Snapshot, no una etiqueta interna:
        // va en español. Antes decía "17 months" y así llegaba a la pantalla.
        Assert.Contains("17 meses", flag.Detail);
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
    public async Task A_save_racing_the_submit_never_lands_after_the_file_is_frozen()
    {
        // The submit-vs-submit case below is guarded by the conditional UPDATE in fn_form_submit.
        // This one is guarded only by the FOR NO KEY UPDATE in fn_form_writable_application:
        // without that lock both requests read submitted_at as NULL, the submit freezes the file,
        // and the save lands afterwards — leaving an expedient whose contents differ from what
        // was declared sent. Asserted on stored timestamps, not on the HTTP codes, because
        // either request may legitimately win the race.
        var (client, applicationId, candidateId) = await SeedCandidateAsync();
        var maestriaId = await QuerySingleAsync<short>("SELECT id FROM education_level WHERE name = 'Maestría'");
        var cursandoId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Cursando'");
        var galileoId  = await QuerySingleAsync<short>("SELECT id FROM university WHERE name = 'Universidad Galileo'");

        await SaveJobAsync(client, applicationId, 1, ValidJob());
        await FinishRequirementsAsync(client, applicationId);

        // Connection 1: opens a transaction and checks writability (acquires FOR NO KEY UPDATE)
        using var conn1 = _fixture.OpenConnection();
        using var tx1   = conn1.BeginTransaction();
        var guard = conn1.QueryFirst<(int? AppId, int? Code)>(
            "SELECT * FROM fn_form_writable_application(@applicationId, @candidateId)",
            new { applicationId, candidateId }, tx1);
        Assert.Equal(applicationId, guard.AppId);
        Assert.Null(guard.Code);

        // Connection 2: attempts submit while Connection 1 holds the lock
        var submitTask = Task.Run(async () =>
        {
            return await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        });

        // Give submit task time to reach database and attempt to acquire the lock
        await Task.Delay(100);

        // With FOR NO KEY UPDATE, the submit task MUST be blocked waiting for tx1
        Assert.False(submitTask.IsCompleted, "Submit should be blocked by the FOR NO KEY UPDATE lock.");

        // Connection 1 writes education and commits
        conn1.Execute(
            "SELECT * FROM fn_form_save_education(@applicationId, @candidateId, @educationLevelId, @universityId, NULL, @programName, @educationStatusId, @termRegime, @termNumber)",
            new
            {
                applicationId, candidateId, educationLevelId = maestriaId, universityId = galileoId,
                programName = "Maestría en Finanzas", educationStatusId = cursandoId, termRegime = "S", termNumber = (short)3
            }, tx1);
        tx1.Commit();

        // Now submit finishes successfully
        var submitResponse = await submitTask;
        Assert.Equal(HttpStatusCode.OK, submitResponse.StatusCode);

        var submittedAt = await QuerySingleAsync<DateTime?>(
            "SELECT submitted_at FROM application WHERE id = @applicationId", new { applicationId });
        Assert.NotNull(submittedAt);

        var writesAfterFreeze = await QuerySingleAsync<int>(
            """
            SELECT count(*) FROM education
             WHERE application_id = @applicationId AND updated_at > @submittedAt
            """,
            new { applicationId, submittedAt });
        Assert.Equal(0, writesAfterFreeze);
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
        var finalizadaId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Finalizada'");
        var education = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = await RequiredLevelIdAsync(),
            institution       = "Colegio Guatemala",
            programName       = "Perito Contador",
            educationStatusId = finalizadaId
        });
        Assert.Equal(HttpStatusCode.OK, education.StatusCode);

        var salary = await client.PutAsJsonAsync($"/api/form/{applicationId}/salary-expectation", new
        {
            salaryExpectation = 10000m
        });
        Assert.Equal(HttpStatusCode.OK, salary.StatusCode);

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
            clientId, positionName = "Gerente", positionTemplateId = templateId, recruiterId,
            salaryMin = 5000m, salaryMax = 8000m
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
        var finalizadaId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Finalizada'");
        var education = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = await RequiredLevelIdAsync(),
            institution       = "Colegio Guatemala",
            programName       = "Perito Contador",
            educationStatusId = finalizadaId
        });
        Assert.Equal(HttpStatusCode.OK, education.StatusCode);

        var salary = await client.PutAsJsonAsync($"/api/form/{applicationId}/salary-expectation", new
        {
            salaryExpectation = 8500m
        });
        Assert.Equal(HttpStatusCode.OK, salary.StatusCode);

        // Before accepting consent & terms, review shows blockers and submit returns 422
        var reviewBefore = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(reviewBefore);
        Assert.False(reviewBefore.ConsentGiven);
        Assert.False(reviewBefore.TermsAccepted);
        Assert.False(reviewBefore.CanSubmit);
        Assert.Contains(reviewBefore.Blockers, b => b.Contains("consentimiento") || b.Contains("términos"));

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

    // ---------------------------------------------------------------- higher education & validation

    [Fact]
    public async Task Higher_education_level_saves_with_catalog_university_or_custom_institution()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        var licLevelId = await QuerySingleAsync<short>("SELECT id FROM education_level WHERE name = 'Licenciatura'");
        var cursandoId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Cursando'");
        var usacId     = await QuerySingleAsync<short>("SELECT id FROM university WHERE name = 'Universidad de San Carlos de Guatemala'");

        // 1. Save with catalog university, Cursando, Semestre 6
        var res1 = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = licLevelId,
            universityId      = usacId,
            programName       = "Ingeniería en Sistemas",
            educationStatusId = cursandoId,
            termRegime        = "S",
            termNumber        = 6
        });
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);

        var review1 = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        var lic1 = review1!.Education.Single(e => e.EducationLevelId == licLevelId);
        Assert.Equal(usacId, lic1.UniversityId);
        Assert.Equal("Universidad de San Carlos de Guatemala", lic1.UniversityName);
        Assert.Null(lic1.Institution);
        Assert.Equal(cursandoId, lic1.EducationStatusId);
        Assert.Equal("Cursando", lic1.StatusName);
        Assert.True(lic1.NeedsTerm);
        Assert.Equal("S", lic1.TermRegime);
        Assert.Equal((short)6, lic1.TermNumber);

        // 2. Correct to custom institution ("Otra"), Pensum cerrado
        var pensumId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Pensum cerrado'");
        var res2 = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = licLevelId,
            institution       = "Universidad Extranjera",
            programName       = "Computer Science",
            educationStatusId = pensumId
        });
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);

        var review2 = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        var lic2 = review2!.Education.Single(e => e.EducationLevelId == licLevelId);
        Assert.Null(lic2.UniversityId);
        Assert.Null(lic2.UniversityName);
        Assert.Equal("Universidad Extranjera", lic2.Institution);
        Assert.Equal(pensumId, lic2.EducationStatusId);
        Assert.Equal("Pensum cerrado", lic2.StatusName);
        Assert.False(lic2.NeedsTerm);
        Assert.Null(lic2.TermRegime);
        Assert.Null(lic2.TermNumber);
    }

    [Fact]
    public async Task Education_payload_validation_rejects_incoherent_inputs()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        var divLevelId = await RequiredLevelIdAsync();
        var licLevelId = await QuerySingleAsync<short>("SELECT id FROM education_level WHERE name = 'Licenciatura'");
        var usacId     = await QuerySingleAsync<short>("SELECT id FROM university WHERE name = 'Universidad de San Carlos de Guatemala'");
        var cursandoId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Cursando'");
        var finalizId  = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Finalizada'");

        // Diversificado cannot have university_id
        var divWithUni = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId = divLevelId,
            universityId     = usacId,
            programName      = "Perito"
        });
        Assert.Equal(HttpStatusCode.BadRequest, divWithUni.StatusCode);

        // Licenciatura with both university_id and institution is rejected
        var licBoth = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId = licLevelId,
            universityId     = usacId,
            institution      = "Custom Uni",
            programName      = "Ingeniería"
        });
        Assert.Equal(HttpStatusCode.BadRequest, licBoth.StatusCode);

        // Licenciatura with neither university_id nor institution is rejected
        var licNeither = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId = licLevelId,
            programName      = "Ingeniería"
        });
        Assert.Equal(HttpStatusCode.BadRequest, licNeither.StatusCode);

        // Semester out of bounds (> 10)
        var sOutOfBounds = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = licLevelId,
            universityId      = usacId,
            programName       = "Ingeniería",
            educationStatusId = cursandoId,
            termRegime        = "S",
            termNumber        = 11
        });
        Assert.Equal(HttpStatusCode.BadRequest, sOutOfBounds.StatusCode);

        // A trimester is 4 per year, so 20 is the last valid one — five years of study.
        var tUpperBound = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = licLevelId,
            universityId      = usacId,
            programName       = "Ingeniería",
            educationStatusId = cursandoId,
            termRegime        = "T",
            termNumber        = 20
        });
        Assert.Equal(HttpStatusCode.OK, tUpperBound.StatusCode);

        // Trimester out of bounds (> 20)
        var tOutOfBounds = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = licLevelId,
            universityId      = usacId,
            programName       = "Ingeniería",
            educationStatusId = cursandoId,
            termRegime        = "T",
            termNumber        = 21
        });
        Assert.Equal(HttpStatusCode.BadRequest, tOutOfBounds.StatusCode);

        // Term regime provided without term number
        var missingTermNum = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = licLevelId,
            universityId      = usacId,
            programName       = "Ingeniería",
            educationStatusId = cursandoId,
            termRegime        = "S"
        });
        Assert.Equal(HttpStatusCode.BadRequest, missingTermNum.StatusCode);

        // Term progress provided on status with needs_term = false (Pensum cerrado / Finalizada)
        var termOnFinalizada = await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = licLevelId,
            universityId      = usacId,
            programName       = "Ingeniería",
            educationStatusId = finalizId,
            termRegime        = "S",
            termNumber        = 10
        });
        Assert.Equal(HttpStatusCode.BadRequest, termOnFinalizada.StatusCode);
    }

    [Fact]
    public async Task Concurrent_education_saves_are_idempotent_and_never_duplicate()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        var levelId = await RequiredLevelIdAsync();
        var statusId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Finalizada'");

        var tasks = Enumerable.Range(1, 10).Select(i =>
            client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
            {
                educationLevelId  = levelId,
                institution       = $"Colegio {i}",
                programName       = "Bachiller",
                educationStatusId = statusId
            }));

        var responses = await Task.WhenAll(tasks);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        var count = await QuerySingleAsync<int>(
            "SELECT count(*) FROM education WHERE application_id = @applicationId AND education_level_id = @levelId",
            new { applicationId, levelId });
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Form_submit_rejects_if_salary_expectation_is_missing()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, ValidJob());
        var finalizadaId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Finalizada'");
        await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = await RequiredLevelIdAsync(),
            institution       = "Colegio Guatemala",
            programName       = "Perito Contador",
            educationStatusId = finalizadaId
        });
        await client.PostAsync($"/api/form/{applicationId}/consent", content: null);

        // Review screen lists salary expectation blocker
        var review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(review);
        Assert.False(review.CanSubmit);
        Assert.Contains(review.Blockers, b => b.Contains("expectativa salarial"));

        // Submit without salary expectation returns 422 UnprocessableEntity
        var submitResponse = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, submitResponse.StatusCode);
        var problem = await submitResponse.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.BusinessRule, problem!.ErrorCode);
    }

    [Fact]
    public async Task Form_submit_rejects_with_42201_if_filled_education_level_lacks_status()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, ValidJob());
        await client.PutAsJsonAsync($"/api/form/{applicationId}/salary-expectation", new { salaryExpectation = 7000m });
        await client.PostAsync($"/api/form/{applicationId}/consent", content: null);

        // Save education WITHOUT educationStatusId (allowed in draft)
        await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId = await RequiredLevelIdAsync(),
            institution      = "Colegio Guatemala",
            programName      = "Perito Contador"
        });

        var review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(review);
        Assert.False(review.CanSubmit);
        Assert.Contains(review.Blockers, b => b.Contains("Indique el estado de sus estudios"));

        var submitResponse = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, submitResponse.StatusCode);
    }

    [Fact]
    public async Task Form_submit_rejects_with_42201_if_status_needing_term_lacks_term_progress()
    {
        var (client, applicationId, _) = await SeedCandidateAsync();
        await SaveJobAsync(client, applicationId, 1, ValidJob());
        await client.PutAsJsonAsync($"/api/form/{applicationId}/salary-expectation", new { salaryExpectation = 7000m });
        await client.PostAsync($"/api/form/{applicationId}/consent", content: null);

        var cursandoId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Cursando'");

        // Save Diversificado as Cursando WITHOUT term progress (allowed in draft)
        await client.PutAsJsonAsync($"/api/form/{applicationId}/education", new
        {
            educationLevelId  = await RequiredLevelIdAsync(),
            institution       = "Colegio Guatemala",
            programName       = "Perito Contador",
            educationStatusId = cursandoId
        });

        var review = await client.GetFromJsonAsync<ReviewBody>($"/api/form/{applicationId}");
        Assert.NotNull(review);
        Assert.False(review.CanSubmit);
        Assert.Contains(review.Blockers, b => b.Contains("semestre o trimestre"));

        var submitResponse = await client.PostAsync($"/api/form/{applicationId}/submit", content: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, submitResponse.StatusCode);
    }

    [Fact]
    public async Task Direct_sql_education_check_constraints_reject_incoherent_rows()
    {
        // The DTO and fn_form_save_education both enforce these, so no request can reach the
        // table in these states. That is exactly why the CHECK needs its own test: it is the
        // last line of defence, and nothing else in the suite would notice it going soft.
        var (_, applicationId, _) = await SeedCandidateAsync();
        using var conn = _fixture.OpenConnection();
        var usacId = await QuerySingleAsync<short>("SELECT id FROM university WHERE name = 'Universidad de San Carlos de Guatemala'");

        static void AssertRejected(Npgsql.NpgsqlConnection conn, string sql, object args, string constraint)
        {
            var ex = Assert.Throws<Npgsql.PostgresException>(() => conn.Execute(sql, args));
            Assert.Equal(constraint, ex.ConstraintName);
        }

        const string insert = """
            INSERT INTO education (application_id, education_level_id, university_id, institution, program_name, term_regime, term_number)
            VALUES (@applicationId, @level, @universityId, @institution, 'Prog', @regime, @number)
            """;

        // A university level with BOTH a catalogue entry and free text.
        AssertRejected(conn, insert,
            new { applicationId, level = (short)2, universityId = (short?)usacId, institution = (string?)"Otra", regime = (string?)null, number = (short?)null },
            "chk_education_institution");

        // A university level with NEITHER — a record that does not say where the person studied.
        AssertRejected(conn, insert,
            new { applicationId, level = (short)2, universityId = (short?)null, institution = (string?)null, regime = (string?)null, number = (short?)null },
            "chk_education_institution");

        // Diversificado with no institution at all.
        AssertRejected(conn, insert,
            new { applicationId, level = (short)1, universityId = (short?)null, institution = (string?)null, regime = (string?)null, number = (short?)null },
            "chk_education_institution");

        // A trimester past the fourth of the fifth year.
        AssertRejected(conn, insert,
            new { applicationId, level = (short)2, universityId = (short?)usacId, institution = (string?)null, regime = (string?)"T", number = (short?)21 },
            "chk_education_term_bounds");

        // Trimester 20 is the last valid one, and must be accepted.
        conn.Execute(insert,
            new { applicationId, level = (short)3, universityId = (short?)usacId, institution = (string?)null, regime = (string?)"T", number = (short?)20 });

        var saved = await QuerySingleAsync<short>(
            "SELECT term_number FROM education WHERE application_id = @applicationId AND education_level_id = 3",
            new { applicationId });
        Assert.Equal((short)20, saved);
    }

    [Fact]
    public async Task Direct_sql_fn_form_save_education_validates_all_guards()
    {
        var (client, applicationId, candidateId) = await SeedCandidateAsync();
        using var conn = _fixture.OpenConnection();
        var usacId = await QuerySingleAsync<short>("SELECT id FROM university WHERE name = 'Universidad de San Carlos de Guatemala'");
        var pensumId = await QuerySingleAsync<short>("SELECT id FROM education_status WHERE name = 'Pensum cerrado'");

        // 1. Unknown education level -> 40001
        var unknownLevel = conn.QueryFirst<(string? Message, int? Code)>(
            "SELECT * FROM fn_form_save_education(@applicationId, @candidateId, 999::smallint, NULL, 'Inst', 'Prog', NULL, NULL, NULL)",
            new { applicationId, candidateId });
        Assert.Equal(40001, unknownLevel.Code);

        // 2. Diversificado with university -> 40001
        var divUni = conn.QueryFirst<(string? Message, int? Code)>(
            "SELECT * FROM fn_form_save_education(@applicationId, @candidateId, 1::smallint, @usacId, 'Inst', 'Prog', NULL, NULL, NULL)",
            new { applicationId, candidateId, usacId });
        Assert.Equal(40001, divUni.Code);

        // 3. Diversificado with status not allowed (Pensum cerrado is not valid for Diversificado) -> 40001
        var divPensum = conn.QueryFirst<(string? Message, int? Code)>(
            "SELECT * FROM fn_form_save_education(@applicationId, @candidateId, 1::smallint, NULL, 'Inst', 'Prog', @pensumId, NULL, NULL)",
            new { applicationId, candidateId, pensumId });
        Assert.Equal(40001, divPensum.Code);

        // 4. University level with both university_id and institution -> 40001
        var uniBoth = conn.QueryFirst<(string? Message, int? Code)>(
            "SELECT * FROM fn_form_save_education(@applicationId, @candidateId, 2::smallint, @usacId, 'Inst', 'Prog', NULL, NULL, NULL)",
            new { applicationId, candidateId, usacId });
        Assert.Equal(40001, uniBoth.Code);

        // 5. Higher level with a university id that does not exist -> 40001
        var uniUnknown = conn.QueryFirst<(string? Message, int? Code)>(
            "SELECT * FROM fn_form_save_education(@applicationId, @candidateId, 2::smallint, 999::smallint, NULL, 'Prog', NULL, NULL, NULL)",
            new { applicationId, candidateId });
        Assert.Equal(40001, uniUnknown.Code);

        // 6. Deactivated university -> 40001. A separate branch from the one above (`AND u.active`),
        // and the test seeds its own university so it never mutates one the other tests rely on.
        var ownUniversityId = conn.QuerySingle<short>(
            "INSERT INTO university (name, active) VALUES (@name, false) RETURNING id",
            new { name = $"Universidad de Prueba {Guid.NewGuid():N}" });

        var uniInactive = conn.QueryFirst<(string? Message, int? Code)>(
            "SELECT * FROM fn_form_save_education(@applicationId, @candidateId, 2::smallint, @ownUniversityId, NULL, 'Prog', NULL, NULL, NULL)",
            new { applicationId, candidateId, ownUniversityId });
        Assert.Equal(40001, uniInactive.Code);
    }

    private sealed record SaveJobBody(
        string CompanyName, string PositionName, DateOnly StartDate, DateOnly? EndDate,
        decimal MonthlySalary, string LeavingReasonCode, string SupervisorRatingCode,
        string SupervisorName, string SupervisorTitle, string? SupervisorPhone, string? SupervisorEmail);

    private sealed record MyApplicationBody(int ApplicationId, string PositionName, bool Writable);
    private sealed record EducationBody(
        int? Id, short EducationLevelId, string LevelName, bool Required,
        short? UniversityId, string? UniversityName, string? Institution, string? ProgramName,
        short? EducationStatusId, string? StatusName, bool? NeedsTerm,
        string? TermRegime, short? TermNumber);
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
