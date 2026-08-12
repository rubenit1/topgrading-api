using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

[Collection(nameof(ApiCollection))]
public sealed class CandidateTests
{
    private readonly ApiFixture _fixture;

    public CandidateTests(ApiFixture fixture) => _fixture = fixture;

    // ---------------------------------------------------------------- access control

    [Theory]
    [InlineData("GET",  "/api/candidate")]
    [InlineData("GET",  "/api/candidate/1")]
    [InlineData("POST", "/api/candidate/enrol")]
    [InlineData("POST", "/api/candidate/1/resend-credentials")]
    [InlineData("GET",  "/api/application")]
    [InlineData("GET",  "/api/application/1")]
    [InlineData("PUT",  "/api/application/1/status")]
    public async Task Anonymous_and_candidate_callers_are_refused(string method, string url)
    {
        // A candidate must never reach the recruiter's view of other people's files.
        var anonymous = await SendAsync(_fixture.CreateAnonymousClient(), method, url);
        var candidate = await SendAsync(_fixture.CreateClientFor(RoleCode.Candidate), method, url);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, candidate.StatusCode);
    }

    // ---------------------------------------------------------------- enrolment

    [Fact]
    public async Task Enrolling_a_new_person_creates_the_account_and_the_application()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi       = NewDpi();

        var response = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = dpi, fullName = "Ana López", email = NewEmail(), vacancyId
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<EnrolBody>();
        Assert.True(body!.CredentialsSent);

        // The generated password never leaves the server.
        Assert.Equal(
            new[] { "applicationId", "candidateId", "credentialsSent", "message" },
            await PropertyNamesAsync(response));

        var account = await QuerySingleAsync<(bool MustChange, DateTime? Expires)>(
            @"SELECT u.must_change_password, u.password_expires_at
                FROM candidate c JOIN app_user u ON u.id = c.app_user_id
               WHERE c.id = @id", new { id = body.CandidateId });

        Assert.True(account.MustChange);
        Assert.NotNull(account.Expires);
    }

    [Fact]
    public async Task The_same_person_applying_again_reuses_the_account_and_keeps_their_password()
    {
        // This is the whole point of separating person from application: a returning candidate
        // must not get a second account, and must not have their password reset under them.
        var staff = await StaffClientAsync();
        var first  = await SeedVacancyAsync(staff);
        var second = await SeedVacancyAsync(staff);
        var dpi    = NewDpi();
        var email  = NewEmail();

        var one = await EnrolAsync(staff, dpi, "Ana López", email, first);
        var hashAfterFirst = await PasswordHashAsync(one.CandidateId);

        var two = await EnrolAsync(staff, dpi, "Ana López", email, second);

        Assert.Equal(one.CandidateId, two.CandidateId);
        Assert.NotEqual(one.ApplicationId, two.ApplicationId);
        Assert.False(two.CredentialsSent);
        Assert.Equal(hashAfterFirst, await PasswordHashAsync(one.CandidateId));

        var applications = await QuerySingleAsync<int>(
            "SELECT count(*) FROM application WHERE candidate_id = @id", new { id = one.CandidateId });
        Assert.Equal(2, applications);
    }

    [Fact]
    public async Task The_same_person_cannot_be_enrolled_twice_in_one_vacancy()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi       = NewDpi();
        var email     = NewEmail();

        await EnrolAsync(staff, dpi, "Ana López", email, vacancyId);

        var second = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = dpi, fullName = "Ana López", email, vacancyId
        });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var problem = await second.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.Duplicate, problem!.ErrorCode);
    }

    [Fact]
    public async Task An_email_that_belongs_to_someone_else_is_rejected()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var email     = NewEmail();

        await EnrolAsync(staff, NewDpi(), "Ana López", email, vacancyId);

        var other = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = NewDpi(), fullName = "Otra Persona", email, vacancyId
        });

        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
    }

    [Fact]
    public async Task Re_enrolling_never_repoints_the_account_to_another_address()
    {
        // The DPI is public information in Guatemala. If enrolment rewrote the account's
        // e-mail, anyone holding it could redirect a stranger's account and then take it over
        // through "forgot my password". Enrolment must leave the account untouched.
        var staff  = await StaffClientAsync();
        var first  = await SeedVacancyAsync(staff);
        var second = await SeedVacancyAsync(staff);
        var dpi    = NewDpi();
        var real   = NewEmail();

        var one = await EnrolAsync(staff, dpi, "Ana López", real, first);
        await EnrolAsync(staff, dpi, "Nombre Falso", "attacker@evil.example", second);

        var stored = await QuerySingleAsync<(string Email, string FullName)>(
            @"SELECT u.email, u.full_name FROM candidate c JOIN app_user u ON u.id = c.app_user_id
               WHERE c.id = @id", new { id = one.CandidateId });

        Assert.Equal(real, stored.Email);
        Assert.Equal("Ana López", stored.FullName);
    }

    [Fact]
    public async Task Changing_contact_details_revokes_the_sessions_and_is_audited()
    {
        // Changing the address a candidate signs in with is a security event, so it is its own
        // operation: it cuts every live session and leaves the previous value on record.
        var staffId  = await SeedStaffAsync(RoleCode.Recruiter);
        var staff    = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);
        var vacancy  = await SeedVacancyAsync(staff);
        var enrolled = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancy);

        await ExecuteAsync(
            @"INSERT INTO refresh_token (app_user_id, family_id, token_hash, expires_at)
              SELECT app_user_id, 99, @hash, now() + interval '1 day'
              FROM candidate WHERE id = @id",
            new { id = enrolled.CandidateId, hash = Guid.NewGuid().ToString("N") });

        var response = await staff.PutAsJsonAsync($"/api/candidate/{enrolled.CandidateId}/contact",
            new { fullName = "Ana López", email = NewEmail() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var live = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM refresh_token r
               JOIN candidate c ON c.app_user_id = r.app_user_id
               WHERE c.id = @id AND r.revoked_at IS NULL", new { id = enrolled.CandidateId });
        Assert.Equal(0, live);

        var audited = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action AND entity_id = @id",
            new { action = AuditAction.CandidateEmailChanged, id = enrolled.CandidateId });
        Assert.Equal(1, audited);
    }

    [Fact]
    public async Task An_email_that_belongs_to_someone_else_cannot_be_taken_over()
    {
        var staff    = await StaffClientAsync();
        var vacancy  = await SeedVacancyAsync(staff);
        var taken    = NewEmail();
        await EnrolAsync(staff, NewDpi(), "Primera", taken, vacancy);
        var second   = await EnrolAsync(staff, NewDpi(), "Segunda", NewEmail(), vacancy);

        var response = await staff.PutAsJsonAsync($"/api/candidate/{second.CandidateId}/contact",
            new { fullName = "Segunda", email = taken });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task A_wildcard_search_term_does_not_dump_the_roster()
    {
        // ILIKE with an unescaped '%' matched everyone, and the audit trail recorded it as an
        // ordinary lookup.
        var staff   = await StaffClientAsync();
        var vacancy = await SeedVacancyAsync(staff);
        await EnrolAsync(staff, NewDpi(), "Alguien Real", NewEmail(), vacancy);

        var found = await staff.GetFromJsonAsync<CandidateBody[]>("/api/candidate?q=%25");

        Assert.Empty(found!);
    }

    [Fact]
    public async Task The_listing_never_carries_the_national_id()
    {
        // A paged dump of the roster would hand over everyone's identity document at once.
        var staff    = await StaffClientAsync();
        var vacancy  = await SeedVacancyAsync(staff);
        var enrolled = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancy);

        var listed = await staff.GetFromJsonAsync<CandidateBody[]>("/api/candidate");
        Assert.All(listed!, c => Assert.True(string.IsNullOrEmpty(c.NationalId)));

        // The single-record read does return it, and that read is audited.
        var detail = await staff.GetFromJsonAsync<CandidateBody>($"/api/candidate/{enrolled.CandidateId}");
        Assert.False(string.IsNullOrEmpty(detail!.NationalId));
        Assert.Equal(enrolled.CandidateId, detail.Id);
    }

    [Fact]
    public async Task Opening_a_candidate_file_is_audited()
    {
        var staffId  = await SeedStaffAsync(RoleCode.Recruiter);
        var staff    = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);
        var vacancy  = await SeedVacancyAsync(staff);
        var enrolled = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancy);

        await staff.GetAsync($"/api/candidate/{enrolled.CandidateId}");

        var audited = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action AND entity_id = @id AND app_user_id = @staffId",
            new { action = AuditAction.CandidateViewed, id = enrolled.CandidateId, staffId });

        Assert.Equal(1, audited);
    }

    [Fact]
    public async Task A_deactivated_account_cannot_be_enrolled_again()
    {
        var staff    = await StaffClientAsync();
        var first    = await SeedVacancyAsync(staff);
        var second   = await SeedVacancyAsync(staff);
        var dpi      = NewDpi();
        var enrolled = await EnrolAsync(staff, dpi, "Ana", NewEmail(), first);

        await ExecuteAsync(
            @"UPDATE app_user SET active = false
               WHERE id = (SELECT app_user_id FROM candidate WHERE id = @id)",
            new { id = enrolled.CandidateId });

        // Enrolling would show the recruiter a candidate who can never sign in.
        var response = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = dpi, fullName = "Ana", email = NewEmail(), vacancyId = second
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task A_final_decision_cannot_be_walked_back()
    {
        // REJECTED -> ACCEPTED -> INTERVIEWING all used to succeed, reopening closed processes.
        var staff    = await StaffClientAsync();
        var vacancy  = await SeedVacancyAsync(staff);
        var enrolled = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancy);

        await ExecuteAsync("UPDATE application SET submitted_at = now() WHERE id = @id",
                           new { id = enrolled.ApplicationId });

        var rejected = await staff.PutAsJsonAsync(
            $"/api/application/{enrolled.ApplicationId}/status", new { statusCode = "REJECTED" });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);

        var reopened = await staff.PutAsJsonAsync(
            $"/api/application/{enrolled.ApplicationId}/status", new { statusCode = "ACCEPTED" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reopened.StatusCode);
    }

    [Fact]
    public async Task Two_recruiters_enrolling_the_same_new_person_do_not_collide()
    {
        // FOR UPDATE locks nothing when the row does not exist yet; without the advisory lock
        // the loser of the race got a 500 from the unique index instead of a clean answer.
        var staff   = await StaffClientAsync();
        var vacancy = await SeedVacancyAsync(staff);
        var dpi     = NewDpi();

        var both = await Task.WhenAll(
            staff.PostAsJsonAsync("/api/candidate/enrol",
                new { nationalId = dpi, fullName = "Ana", email = NewEmail(), vacancyId = vacancy }),
            staff.PostAsJsonAsync("/api/candidate/enrol",
                new { nationalId = dpi, fullName = "Ana", email = NewEmail(), vacancyId = vacancy }));

        Assert.DoesNotContain(both, r => r.StatusCode == HttpStatusCode.InternalServerError);
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.OK));

        var people = await QuerySingleAsync<int>(
            "SELECT count(*) FROM candidate WHERE national_id = @dpi", new { dpi });
        Assert.Equal(1, people);
    }

    [Fact]
    public async Task The_sql_guard_on_candidate_driven_states_holds_on_its_own()
    {
        // The HTTP test for this returns 400 from the DTO regex, so the SQL guard behind it
        // had no coverage at all: relaxing the regex would have opened the path silently.
        var staff    = await StaffClientAsync();
        var vacancy  = await SeedVacancyAsync(staff);
        var enrolled = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancy);

        await ExecuteAsync("UPDATE application SET submitted_at = now() WHERE id = @id",
                           new { id = enrolled.ApplicationId });

        var code = await QuerySingleAsync<int?>(
            "SELECT code FROM fn_crud_application('S', @id, NULL, NULL, 'COMPLETED')",
            new { id = enrolled.ApplicationId });

        Assert.Equal(ErrorCode.BusinessRule, code);
    }

    [Fact]
    public async Task A_closed_vacancy_takes_no_new_candidates()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open", new { open = false });

        var response = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = NewDpi(), fullName = "Tarde", email = NewEmail(), vacancyId
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_vacancy_is_rejected()
    {
        var staff = await StaffClientAsync();

        var response = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = NewDpi(), fullName = "Nadie", email = NewEmail(), vacancyId = 999999
        });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("123")]                 // too short
    [InlineData("12345678901234")]      // too long
    [InlineData("12345678901a1")]       // not digits
    public async Task An_invalid_dpi_is_rejected(string nationalId)
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);

        var response = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId, fullName = "Ana", email = NewEmail(), vacancyId
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_invalid_payload_is_rejected()
    {
        var staff = await StaffClientAsync();

        var response = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = "", fullName = "", email = "not-an-email", vacancyId = 0
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------------------------------------------------------------- search

    [Theory]
    [InlineData("dpi")]
    [InlineData("email")]
    [InlineData("name")]
    public async Task A_candidate_is_found_by_the_three_things_a_recruiter_has_at_hand(string by)
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi       = NewDpi();
        var email     = NewEmail();
        var name      = $"Buscable {Guid.NewGuid():N}"[..24];

        var enrolled = await EnrolAsync(staff, dpi, name, email, vacancyId);

        var term = by switch { "dpi" => dpi, "email" => email, _ => name };
        var found = await staff.GetFromJsonAsync<CandidateBody[]>($"/api/candidate?q={Uri.EscapeDataString(term)}");

        Assert.Contains(found!, c => c.Id == enrolled.CandidateId);
    }

    [Fact]
    public async Task Searching_by_national_id_is_written_to_the_audit_trail()
    {
        // Pulling a specific person's file by their DPI is the most direct access there is.
        var staffId = await SeedStaffAsync(RoleCode.Recruiter);
        var staff   = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);

        await staff.GetAsync($"/api/candidate?q={NewDpi()}");

        var audited = await QuerySingleAsync<int>(
            "SELECT count(*) FROM audit_event WHERE action = @action AND app_user_id = @staffId",
            new { action = AuditAction.CandidateSearched, staffId });

        Assert.Equal(1, audited);
    }

    [Fact]
    public async Task An_unknown_candidate_returns_not_found()
    {
        var staff = await StaffClientAsync();

        var response = await staff.GetAsync("/api/candidate/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------------------------------------------------------------- credentials

    [Fact]
    public async Task Resending_credentials_replaces_the_password_and_forces_a_change()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var enrolled  = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancyId);

        await ExecuteAsync(
            @"UPDATE app_user SET must_change_password = false
               WHERE id = (SELECT app_user_id FROM candidate WHERE id = @id)",
            new { id = enrolled.CandidateId });

        var before   = await PasswordHashAsync(enrolled.CandidateId);
        var response = await staff.PostAsync(
            $"/api/candidate/{enrolled.CandidateId}/resend-credentials", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { "message" }, await PropertyNamesAsync(response));
        Assert.NotEqual(before, await PasswordHashAsync(enrolled.CandidateId));

        var mustChange = await QuerySingleAsync<bool>(
            @"SELECT u.must_change_password FROM candidate c JOIN app_user u ON u.id = c.app_user_id
               WHERE c.id = @id", new { id = enrolled.CandidateId });
        Assert.True(mustChange);
    }

    [Fact]
    public async Task Resending_credentials_to_an_unknown_candidate_returns_not_found()
    {
        var staff = await StaffClientAsync();

        var response = await staff.PostAsync("/api/candidate/999999/resend-credentials", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------------------------------------------------------------- applications

    [Fact]
    public async Task Applications_are_listed_and_filtered_by_vacancy()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var enrolled  = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancyId);

        var listed = await staff.GetFromJsonAsync<ApplicationBody[]>(
            $"/api/application?vacancyId={vacancyId}");

        var application = Assert.Single(listed!);
        Assert.Equal(enrolled.ApplicationId, application.Id);
        Assert.Equal("INVITED", application.StatusCode);
        Assert.Null(application.SubmittedAt);
    }

    [Fact]
    public async Task An_unknown_application_returns_not_found()
    {
        var staff = await StaffClientAsync();

        var response = await staff.GetAsync("/api/application/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Evaluation_states_are_refused_until_the_candidate_submits()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var enrolled  = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancyId);

        var early = await staff.PutAsJsonAsync(
            $"/api/application/{enrolled.ApplicationId}/status", new { statusCode = "EVALUATED" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, early.StatusCode);

        await ExecuteAsync("UPDATE application SET submitted_at = now() WHERE id = @id",
                           new { id = enrolled.ApplicationId });

        var later = await staff.PutAsJsonAsync(
            $"/api/application/{enrolled.ApplicationId}/status", new { statusCode = "EVALUATED" });
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
    }

    [Theory]
    [InlineData("INVITED")]
    [InlineData("FILLING")]
    [InlineData("COMPLETED")]
    public async Task The_states_driven_by_the_candidate_cannot_be_set_by_hand(string statusCode)
    {
        // A COMPLETED application set by a recruiter would have no submission behind it.
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var enrolled  = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancyId);

        var response = await staff.PutAsJsonAsync(
            $"/api/application/{enrolled.ApplicationId}/status", new { statusCode });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Changing_the_status_of_an_unknown_application_returns_not_found()
    {
        var staff = await StaffClientAsync();

        var response = await staff.PutAsJsonAsync(
            "/api/application/999999/status", new { statusCode = "EVALUATED" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Listing_respects_the_page_size()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        await EnrolAsync(staff, NewDpi(), "Uno", NewEmail(), vacancyId);
        await EnrolAsync(staff, NewDpi(), "Dos", NewEmail(), vacancyId);

        var page = await staff.GetFromJsonAsync<ApplicationBody[]>(
            $"/api/application?vacancyId={vacancyId}&page=1&pageSize=1");

        Assert.Single(page!);
    }

    // ---------------------------------------------------------------- helpers

    private static string NewDpi() =>
        string.Concat(Enumerable.Range(0, 13).Select(_ => Random.Shared.Next(10).ToString()));

    private static string NewEmail() => $"cand-{Guid.NewGuid():N}@example.com";

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);

        if (method != "GET")
            request.Content = JsonContent.Create(new
            {
                nationalId = "1234567890123", fullName = "x", email = "x@example.com",
                vacancyId = 1, statusCode = "EVALUATED"
            });

        return client.SendAsync(request);
    }

    private async Task<EnrolBody> EnrolAsync(
        HttpClient staff, string dpi, string name, string email, int vacancyId)
    {
        var response = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = dpi, fullName = name, email, vacancyId
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<EnrolBody>())!;
    }

    private async Task<int> SeedStaffAsync(string roleCode) =>
        await QuerySingleAsync<int>(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id)
              SELECT 'Staff', @email, 'x', r.id FROM role r WHERE r.code = @roleCode
              RETURNING id",
            new { email = $"staff-{Guid.NewGuid():N}@example.com", roleCode });

    private async Task<HttpClient> StaffClientAsync() =>
        _fixture.CreateClientFor(RoleCode.Recruiter, await SeedStaffAsync(RoleCode.Recruiter));

    private async Task<int> SeedVacancyAsync(HttpClient staff)
    {
        var client = await staff.PostAsJsonAsync("/api/client",
            new { name = $"Cliente {Guid.NewGuid():N}"[..24] });
        var clientId = (await client.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var templateId = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedStaffAsync(RoleCode.Recruiter);

        var vacancy = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Gerente", positionTemplateId = templateId, recruiterId
        });

        return (await vacancy.Content.ReadFromJsonAsync<CreatedBody>())!.Id;
    }

    private async Task<string> PasswordHashAsync(int candidateId) =>
        await QuerySingleAsync<string>(
            @"SELECT u.password_hash FROM candidate c JOIN app_user u ON u.id = c.app_user_id
               WHERE c.id = @candidateId", new { candidateId });

    private static async Task<string[]> PropertyNamesAsync(HttpResponseMessage response)
    {
        using var document = System.Text.Json.JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        return document.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray();
    }

    private async Task ExecuteAsync(string sql, object? args = null)
    {
        using var connection = _fixture.OpenConnection();
        await connection.ExecuteAsync(sql, args);
    }

    private async Task<T> QuerySingleAsync<T>(string sql, object? args = null)
    {
        using var connection = _fixture.OpenConnection();
        return await connection.QuerySingleAsync<T>(sql, args);
    }

    private sealed record EnrolBody(int CandidateId, int ApplicationId, bool CredentialsSent, string Message);
    private sealed record CandidateBody(int Id, string? NationalId, string FullName, string Email);
    private sealed record ApplicationBody(int Id, string StatusCode, DateTime? SubmittedAt);
    private sealed record CreatedBody(int Id, string Message);
    private sealed record ProblemBody(int Status, int ErrorCode);
}
