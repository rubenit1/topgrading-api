using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class CandidateTests : IntegrationTest
{
    public CandidateTests(ApiFixture fixture) : base(fixture) { }

    // ---------------------------------------------------------------- access control

    [Theory]
    [InlineData("GET",  "/api/candidate")]
    [InlineData("GET",  "/api/candidate/1")]
    [InlineData("POST", "/api/candidate/enrol")]
    [InlineData("POST", "/api/candidate/create")]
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
        Assert.True(body!.IsNewPerson);
        Assert.True(body.CredentialsIssued);
        Assert.Equal("Ana López", body.FullName);
        // Este host no tiene SMTP: la contraseña se generó pero el correo no salió, y la
        // respuesta lo dice en vez de afirmar que llegó.
        Assert.False(body.CredentialsSent);

        // The generated password never leaves the server.
        Assert.Equal(
            new[] { "applicationId", "candidateId", "credentialsIssued", "credentialsSent", "fullName", "isNewPerson", "message" },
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
        Assert.False(two.CredentialsIssued);
        Assert.False(two.IsNewPerson);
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

        // El código dice cuál de los dos campos chocó: sin esto la pantalla no puede decir si hay
        // que buscar a la persona (DPI repetido) o escribir otro correo.
        var problem = await other.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.DuplicateEmail, problem!.ErrorCode);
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

    // ---------------------------------------------------------------- independent candidate creation

    [Fact]
    public async Task Creating_a_candidate_in_global_pool_creates_the_account_and_records_audit_event()
    {
        var staffId = await SeedUserAsync(RoleCode.Recruiter);
        var staff   = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);
        var dpi     = NewDpi();
        var email   = NewEmail();

        var response = await staff.PostAsJsonAsync("/api/candidate/create", new
        {
            nationalId = dpi, fullName = "Rubén Pérez", email
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<CreateCandidateBody>();
        Assert.NotNull(body);
        Assert.True(body.CredentialsSent);
        Assert.True(body.CandidateId > 0);

        Assert.Equal(
            new[] { "candidateId", "credentialsSent", "message" },
            await PropertyNamesAsync(response));

        var candidateExists = await QuerySingleAsync<int>(
            "SELECT count(*) FROM candidate WHERE id = @id", new { id = body.CandidateId });
        Assert.Equal(1, candidateExists);

        var applications = await QuerySingleAsync<int>(
            "SELECT count(*) FROM application WHERE candidate_id = @id", new { id = body.CandidateId });
        Assert.Equal(0, applications);

        var account = await QuerySingleAsync<(bool MustChange, DateTime? Expires)>(
            @"SELECT u.must_change_password, u.password_expires_at
                FROM candidate c JOIN app_user u ON u.id = c.app_user_id
               WHERE c.id = @id", new { id = body.CandidateId });
        Assert.True(account.MustChange);
        Assert.NotNull(account.Expires);

        var audited = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action AND entity_id = @id AND app_user_id = @actorId",
            new { action = AuditAction.CandidateCreated, id = body.CandidateId, actorId = staffId });
        Assert.Equal(1, audited);
    }

    // Los dos duplicados tienen código propio porque la pantalla los corrige distinto: un DPI
    // repetido manda a buscar a la persona en el banco, un correo repetido manda a escribir otro.
    // Mientras compartían 40901 el mensaje sólo podía nombrar los dos y dejar adivinando.
    [Fact]
    public async Task Creating_a_candidate_with_duplicate_dpi_returns_40905()
    {
        var staff = await StaffClientAsync();
        var dpi   = NewDpi();

        var first = await staff.PostAsJsonAsync("/api/candidate/create", new
        {
            nationalId = dpi, fullName = "Rubén Pérez", email = NewEmail()
        });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var second = await staff.PostAsJsonAsync("/api/candidate/create", new
        {
            nationalId = dpi, fullName = "Otro Nombre", email = NewEmail()
        });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var problem = await second.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.DuplicateNationalId, problem!.ErrorCode);
    }

    [Fact]
    public async Task Creating_a_candidate_with_duplicate_email_returns_40906()
    {
        var staff = await StaffClientAsync();
        var email = NewEmail();

        var first = await staff.PostAsJsonAsync("/api/candidate/create", new
        {
            nationalId = NewDpi(), fullName = "Rubén Pérez", email
        });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var second = await staff.PostAsJsonAsync("/api/candidate/create", new
        {
            nationalId = NewDpi(), fullName = "Otro Nombre", email
        });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var problem = await second.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.DuplicateEmail, problem!.ErrorCode);
    }

    [Fact]
    public async Task Changing_contact_details_revokes_the_sessions_and_is_audited()
    {
        // Changing the address a candidate signs in with is a security event, so it is its own
        // operation: it cuts every live session and leaves the previous value on record.
        var staffId  = await SeedUserAsync(RoleCode.Recruiter);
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

        // El mismo hecho —ese correo ya es de otra cuenta— responde el mismo código en los tres
        // caminos que lo detectan. Mientras este assert miraba sólo el 409, esta ruta se quedó
        // devolviendo 40901 cuando las otras dos ya daban 40906, y nada lo señaló.
        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.DuplicateEmail, problem!.ErrorCode);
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
    public async Task The_listing_carries_only_the_last_four_digits_of_the_national_id()
    {
        // Una lista paginada con documentos completos entregaria el DPI de todo el banco de una
        // sola llamada. Devolver nada dejaba imposible distinguir dos nombres parecidos sin abrir
        // cada ficha, asi que van cuatro digitos: alcanzan para desempatar y no identifican a nadie.
        var staff    = await StaffClientAsync();
        var vacancy  = await SeedVacancyAsync(staff);
        var dpi      = NewDpi();
        var enrolled = await EnrolAsync(staff, dpi, "Ana", NewEmail(), vacancy);

        var listed = await staff.GetFromJsonAsync<CandidateListBody[]>("/api/candidate");

        // La fila de esta persona trae exactamente los ultimos cuatro, y el numero completo no
        // aparece en ninguna fila del listado.
        var row = Assert.Single(listed!, c => c.Id == enrolled.CandidateId);
        Assert.Equal(dpi[^4..], row.NationalIdLast4);
        Assert.All(listed!, c => Assert.Equal(4, c.NationalIdLast4?.Length ?? 0));

        var payload = await staff.GetStringAsync("/api/candidate");
        Assert.DoesNotContain(dpi, payload);

        // La lectura individual si lo devuelve entero, y esa lectura queda auditada.
        var detail = await staff.GetFromJsonAsync<CandidateBody>($"/api/candidate/{enrolled.CandidateId}");
        Assert.Equal(dpi, detail!.NationalId);
        Assert.Equal(enrolled.CandidateId, detail.Id);
    }

    [Fact]
    public async Task Opening_a_candidate_file_is_audited()
    {
        var staffId  = await SeedUserAsync(RoleCode.Recruiter);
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
        var close = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = (short)2 });   // 2 = Desierto, seeded in V019
        close.EnsureSuccessStatusCode();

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
    [InlineData("1609010070101")]       // wrong check digit (expected 6, got 7)
    [InlineData("1609010060001")]       // department 00 out of range
    [InlineData("1609010062301")]       // department 23 out of range
    [InlineData("1609010061806")]       // municipality 06 in department 18 (only has 5)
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
    public async Task A_valid_dpi_is_accepted_on_enrolment()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);

        // DPI 1609010060101: 1*2 + 6*3 + 0*4 + 9*5 + 0*6 + 1*7 + 0*8 + 0*9 = 72; 72 % 11 = 6; dept 01, muni 01
        var response = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = "1609010060101", fullName = "Ana López", email = NewEmail(), vacancyId
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("1609010070101")]       // wrong check digit (expected 6, got 7)
    [InlineData("1609010060001")]       // department 00 out of range
    [InlineData("1609010062301")]       // department 23 out of range
    [InlineData("1609010061806")]       // municipality 06 in department 18 (only has 5)
    public async Task Direct_sql_fn_candidate_enrol_rejects_invalid_dpi(string nationalId)
    {
        var staff = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);

        var result = await QuerySingleAsync<(string Message, int Code)>(
            @"SELECT message, code FROM fn_candidate_enrol(
                @nationalId, 'Ana Direct', @email, @vacancyId, 'hash', now() + interval '7 days', 1)",
            new { nationalId, email = NewEmail(), vacancyId });

        Assert.Equal(40001, result.Code);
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
        var staffId = await SeedUserAsync(RoleCode.Recruiter);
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

    // ---------------------------------------------------------------- DPI audit & protection (Fase 1)

    [Fact]
    public async Task Reading_a_candidate_record_writes_candidate_viewed_audit_event_with_actor()
    {
        var staffId   = await SeedUserAsync(RoleCode.Recruiter);
        var staff     = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);
        var vacancyId = await SeedVacancyAsync(staff);
        var dpi       = NewDpi();
        var enrolled  = await EnrolAsync(staff, dpi, "Ana Audit", NewEmail(), vacancyId);

        var response = await staff.GetAsync($"/api/candidate/{enrolled.CandidateId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var candidate = await response.Content.ReadFromJsonAsync<CandidateBody>();
        Assert.NotNull(candidate);
        Assert.Equal(dpi, candidate.NationalId);

        var audited = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action
                 AND entity_name = @entity
                 AND entity_id = @id
                 AND app_user_id = @staffId",
            new
            {
                action   = AuditAction.CandidateViewed,
                entity   = AuditEntity.Candidate,
                id       = enrolled.CandidateId,
                staffId
            });

        Assert.Equal(1, audited);
    }

    [Fact]
    public async Task Candidate_search_and_list_never_returns_populated_national_id()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var uniqueDpi = NewDpi();
        var name      = $"Guard_{Guid.NewGuid():N}"[..18];
        var enrolled  = await EnrolAsync(staff, uniqueDpi, name, NewEmail(), vacancyId);

        // Test search by term
        var searchResults = await staff.GetFromJsonAsync<CandidateBody[]>($"/api/candidate?q={Uri.EscapeDataString(name)}");
        Assert.NotNull(searchResults);
        var foundInSearch = searchResults.FirstOrDefault(c => c.Id == enrolled.CandidateId);
        Assert.NotNull(foundInSearch);
        Assert.True(string.IsNullOrEmpty(foundInSearch.NationalId));
        Assert.DoesNotContain(uniqueDpi, foundInSearch.NationalId ?? "");

        // Test general list without search term
        var listResults = await staff.GetFromJsonAsync<CandidateBody[]>("/api/candidate?page=1&pageSize=50");
        Assert.NotNull(listResults);
        Assert.NotEmpty(listResults);
        Assert.All(listResults, c => Assert.True(string.IsNullOrEmpty(c.NationalId)));
    }

    [Fact]
    public async Task Candidate_endpoints_enforce_role_based_access_control_and_zero_trust()
    {
        var anonymous = _fixture.CreateAnonymousClient();
        var candidate = _fixture.CreateClientFor(RoleCode.Candidate);

        // Anonymous callers
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/candidate")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/candidate/1")).StatusCode);

        // Candidate role callers cannot list or read staff candidate endpoints
        Assert.Equal(HttpStatusCode.Forbidden, (await candidate.GetAsync("/api/candidate")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await candidate.GetAsync("/api/candidate/1")).StatusCode);
    }

    [Fact]
    public async Task Candidate_cannot_access_another_candidates_pii_or_photo()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var cand1     = await EnrolAsync(staff, NewDpi(), "Cand One", NewEmail(), vacancyId);
        var cand2     = await EnrolAsync(staff, NewDpi(), "Cand Two", NewEmail(), vacancyId);

        var cand1UserId = await QuerySingleAsync<int>(
            "SELECT app_user_id FROM candidate WHERE id = @id", new { id = cand1.CandidateId });
        var cand1Client = _fixture.CreateClientFor(RoleCode.Candidate, cand1UserId);

        // Candidate 1 trying to read Candidate 2's details or photo
        var readOther = await cand1Client.GetAsync($"/api/candidate/{cand2.CandidateId}");
        Assert.Equal(HttpStatusCode.Forbidden, readOther.StatusCode);

        var photoOther = await cand1Client.GetAsync($"/api/candidate/{cand2.CandidateId}/photo");
        Assert.Equal(HttpStatusCode.Unauthorized, photoOther.StatusCode);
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

    [Fact]
    public async Task Resending_credentials_more_than_three_times_in_fifteen_minutes_is_rate_limited()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var enrolled  = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancyId);

        // Enrolment records the 1st delivery. 2 more are permitted in the 15-minute window.
        var resend1 = await staff.PostAsync($"/api/candidate/{enrolled.CandidateId}/resend-credentials", content: null);
        Assert.Equal(HttpStatusCode.OK, resend1.StatusCode);

        var resend2 = await staff.PostAsync($"/api/candidate/{enrolled.CandidateId}/resend-credentials", content: null);
        Assert.Equal(HttpStatusCode.OK, resend2.StatusCode);

        // 4th delivery within 15 minutes is rate limited (429 / 42901)
        var resend3 = await staff.PostAsync($"/api/candidate/{enrolled.CandidateId}/resend-credentials", content: null);
        Assert.Equal((HttpStatusCode)429, resend3.StatusCode);

        var problem = await resend3.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.ResendRateLimited, problem!.ErrorCode);
    }

    [Fact]
    public async Task Resending_credentials_to_a_candidate_with_only_closed_vacancies_is_rejected()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var enrolled  = await EnrolAsync(staff, NewDpi(), "Ana", NewEmail(), vacancyId);

        // Close the only vacancy the candidate is enrolled in
        var close = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = (short)2 });   // 2 = Desierto, seeded in V019
        close.EnsureSuccessStatusCode();

        var response = await staff.PostAsync(
            $"/api/candidate/{enrolled.CandidateId}/resend-credentials", content: null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.VacancyClosed, problem!.ErrorCode);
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

    [Fact]
    public async Task Applications_are_filtered_by_recruiter_id()
    {
        var staff      = await StaffClientAsync();
        var recruiter1 = await SeedUserAsync(RoleCode.Recruiter);
        var recruiter2 = await SeedUserAsync(RoleCode.Recruiter);

        var templateId = await QuerySingleAsync<short>("SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var client = await staff.PostAsJsonAsync("/api/client", new { name = $"Client {Guid.NewGuid():N}"[..24] });
        var clientId = (await client.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var vac1 = await staff.PostAsJsonAsync("/api/vacancy", new { clientId, positionName = "Pos1", positionTemplateId = templateId, recruiterId = recruiter1, salaryMin = 5000m, salaryMax = 8000m });
        var vac1Id = (await vac1.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var vac2 = await staff.PostAsJsonAsync("/api/vacancy", new { clientId, positionName = "Pos2", positionTemplateId = templateId, recruiterId = recruiter2, salaryMin = 5000m, salaryMax = 8000m });
        var vac2Id = (await vac2.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var app1 = await EnrolAsync(staff, NewDpi(), "Cand1", NewEmail(), vac1Id);
        var app2 = await EnrolAsync(staff, NewDpi(), "Cand2", NewEmail(), vac2Id);

        var listR1 = await staff.GetFromJsonAsync<ApplicationBody[]>($"/api/application?recruiterId={recruiter1}");
        Assert.NotNull(listR1);
        Assert.Contains(listR1, a => a.Id == app1.ApplicationId);
        Assert.DoesNotContain(listR1, a => a.Id == app2.ApplicationId);

        var listR2 = await staff.GetFromJsonAsync<ApplicationBody[]>($"/api/application?recruiterId={recruiter2}");
        Assert.NotNull(listR2);
        Assert.Contains(listR2, a => a.Id == app2.ApplicationId);
        Assert.DoesNotContain(listR2, a => a.Id == app1.ApplicationId);
    }

    [Fact]
    public async Task Applications_are_filtered_by_submitted_flag()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var appUnsub  = await EnrolAsync(staff, NewDpi(), "Unsubmitted", NewEmail(), vacancyId);
        var appSub    = await EnrolAsync(staff, NewDpi(), "Submitted", NewEmail(), vacancyId);

        await ExecuteAsync("UPDATE application SET submitted_at = now() WHERE id = @id", new { id = appSub.ApplicationId });

        var submittedTrue = await staff.GetFromJsonAsync<ApplicationBody[]>($"/api/application?vacancyId={vacancyId}&submitted=true");
        Assert.NotNull(submittedTrue);
        Assert.Contains(submittedTrue, a => a.Id == appSub.ApplicationId);
        Assert.DoesNotContain(submittedTrue, a => a.Id == appUnsub.ApplicationId);
        Assert.All(submittedTrue, a => Assert.NotNull(a.SubmittedAt));

        var submittedFalse = await staff.GetFromJsonAsync<ApplicationBody[]>($"/api/application?vacancyId={vacancyId}&submitted=false");
        Assert.NotNull(submittedFalse);
        Assert.Contains(submittedFalse, a => a.Id == appUnsub.ApplicationId);
        Assert.DoesNotContain(submittedFalse, a => a.Id == appSub.ApplicationId);
        Assert.All(submittedFalse, a => Assert.Null(a.SubmittedAt));

        var omitted = await staff.GetFromJsonAsync<ApplicationBody[]>($"/api/application?vacancyId={vacancyId}");
        Assert.NotNull(omitted);
        Assert.Contains(omitted, a => a.Id == appSub.ApplicationId);
        Assert.Contains(omitted, a => a.Id == appUnsub.ApplicationId);
    }

    [Fact]
    public async Task Applications_are_ordered_with_oldest_submitted_waiting_first()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var app1      = await EnrolAsync(staff, NewDpi(), "OldSubmitted", NewEmail(), vacancyId);
        var app2      = await EnrolAsync(staff, NewDpi(), "NewSubmitted", NewEmail(), vacancyId);

        await ExecuteAsync("UPDATE application SET submitted_at = now() - interval '2 days' WHERE id = @id", new { id = app1.ApplicationId });
        await ExecuteAsync("UPDATE application SET submitted_at = now() - interval '1 hour' WHERE id = @id", new { id = app2.ApplicationId });

        var list = await staff.GetFromJsonAsync<ApplicationBody[]>($"/api/application?vacancyId={vacancyId}&submitted=true");
        Assert.NotNull(list);
        Assert.True(list.Length >= 2);
        var ids = list.Select(a => a.Id).ToArray();
        Assert.True(Array.IndexOf(ids, app1.ApplicationId) < Array.IndexOf(ids, app2.ApplicationId));
    }

    [Fact]
    public async Task Application_total_count_reflects_actual_unpaginated_total()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        for (int i = 0; i < 5; i++)
        {
            await EnrolAsync(staff, NewDpi(), $"Cand{i}", NewEmail(), vacancyId);
        }

        var page = await staff.GetFromJsonAsync<ApplicationBody[]>($"/api/application?vacancyId={vacancyId}&page=1&pageSize=2");
        Assert.NotNull(page);
        Assert.Equal(2, page.Length);
        Assert.All(page, a => Assert.Equal(5, a.TotalCount));
    }

    [Fact]
    public async Task Application_dto_indicates_whether_vacancy_is_open()
    {
        var staff     = await StaffClientAsync();
        var vacancyId = await SeedVacancyAsync(staff);
        var app       = await EnrolAsync(staff, NewDpi(), "Cand", NewEmail(), vacancyId);

        var before = await staff.GetFromJsonAsync<ApplicationBody>($"/api/application/{app.ApplicationId}");
        Assert.NotNull(before);
        Assert.True(before.VacancyOpen);

        await ExecuteAsync("UPDATE vacancy SET open = false WHERE id = @id", new { id = vacancyId });

        var after = await staff.GetFromJsonAsync<ApplicationBody>($"/api/application/{app.ApplicationId}");
        Assert.NotNull(after);
        Assert.False(after.VacancyOpen);
    }

    // ---------------------------------------------------------------- helpers

    private static string NewDpi() => NewValidDpi();

    private static string NewEmail() => $"cand-{Guid.NewGuid():N}@example.com";

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);

        if (method != "GET")
            request.Content = JsonContent.Create(new
            {
                nationalId = "1609010060101", fullName = "x", email = "x@example.com",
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

    private async Task<int> SeedVacancyAsync(HttpClient staff)
    {
        var client = await staff.PostAsJsonAsync("/api/client",
            new { name = $"Cliente {Guid.NewGuid():N}"[..24] });
        var clientId = (await client.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var templateId = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);

        var vacancy = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Gerente", positionTemplateId = templateId, recruiterId,
            salaryMin = 5000m, salaryMax = 8000m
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



    private sealed record EnrolBody(int CandidateId, int ApplicationId, bool IsNewPerson, string FullName, bool CredentialsIssued, bool CredentialsSent, string Message);
    private sealed record CreateCandidateBody(int CandidateId, bool CredentialsSent, string Message);
    private sealed record CandidateBody(int Id, string? NationalId, string FullName, string Email);
    private sealed record CandidateListBody(int Id, string? NationalIdLast4, string FullName, string Email);
    private sealed record ApplicationBody(int Id, string StatusCode, DateTime? SubmittedAt, long TotalCount, bool VacancyOpen);
    private sealed record CreatedBody(int Id, string Message);
}
