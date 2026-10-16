using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.DTOs.Vacancy;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class VacancyTests : IntegrationTest
{
    public VacancyTests(ApiFixture fixture) : base(fixture) { }

    // ---------------------------------------------------------------- access control

    [Theory]
    [InlineData("GET",    "/api/client")]
    [InlineData("POST",   "/api/client")]
    [InlineData("GET",    "/api/client/1")]
    [InlineData("PUT",    "/api/client/1")]
    [InlineData("DELETE", "/api/client/1")]
    [InlineData("POST",   "/api/client/1/reactivate")]
    [InlineData("GET",    "/api/vacancy")]
    [InlineData("POST",   "/api/vacancy")]
    [InlineData("GET",    "/api/vacancy/1")]
    [InlineData("PUT",    "/api/vacancy/1")]
    [InlineData("DELETE", "/api/vacancy/1")]
    [InlineData("PUT",    "/api/vacancy/1/open")]
    [InlineData("GET",    "/api/vacancy/1/competencies")]
    [InlineData("PUT",    "/api/vacancy/1/competencies")]
    [InlineData("GET",    "/api/vacancy/1/culturequestions")]
    [InlineData("PUT",    "/api/vacancy/1/culturequestions")]
    public async Task Anonymous_and_candidate_callers_are_refused(string method, string url)
    {
        var anonymous = await SendAsync(_fixture.CreateAnonymousClient(), method, url);
        var candidate = await SendAsync(_fixture.CreateClientFor(RoleCode.Candidate), method, url);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, candidate.StatusCode);
    }

    [Fact]
    public async Task A_recruiter_manages_clients_and_vacancies()
    {
        // Unlike the catalogue, this is day-to-day recruiting work: no Admin required.
        var recruiter = await ClientForAsync(RoleCode.Recruiter);

        var response = await recruiter.PostAsJsonAsync("/api/client", new { name = UniqueName() });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // ---------------------------------------------------------------- clients

    [Fact]
    public async Task A_duplicate_client_name_is_rejected()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var name  = UniqueName();

        await staff.PostAsJsonAsync("/api/client", new { name });
        var second = await staff.PostAsJsonAsync("/api/client", new { name = name.ToUpperInvariant() });

        // Case-insensitive: two clients spelled differently would make every listing ambiguous.
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task An_empty_client_name_is_rejected()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        var response = await staff.PostAsJsonAsync("/api/client", new { name = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_client_returns_not_found()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        var response = await staff.GetAsync("/api/client/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_client_with_open_vacancies_cannot_be_deactivated()
    {
        var staff = await ClientForAsync(RoleCode.Admin);
        var (clientId, _) = await SeedVacancyAsync(staff);

        var response = await staff.DeleteAsync($"/api/client/{clientId}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task A_client_without_open_vacancies_is_deactivated()
    {
        var staff = await ClientForAsync(RoleCode.Admin);
        var (clientId, vacancyId) = await SeedVacancyAsync(staff);

        var close = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = (short)2 });   // 2 = Desierto, seeded in V019
        close.EnsureSuccessStatusCode();
        var response = await staff.DeleteAsync($"/api/client/{clientId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---------------------------------------------------------------- vacancies

    [Fact]
    public async Task Creating_a_vacancy_copies_the_template_competencies()
    {
        var staff = await StaffClientAsync();
        var (_, vacancyId) = await SeedVacancyAsync(staff);

        var competencies = await staff.GetFromJsonAsync<VacancyCompetencyBody[]>(
            $"/api/vacancy/{vacancyId}/competencies");

        Assert.Equal(29, competencies!.Count(c => c.Number is >= 1 and <= 50));
        Assert.All(competencies, c => Assert.False(c.Scored));
    }

    [Fact]
    public async Task Editing_a_template_afterwards_does_not_touch_existing_vacancies()
    {
        // This is the whole reason the competencies are copied instead of referenced: an
        // evaluation under way must not change because someone edited a template.
        // Uses ADMINISTRATIVE, which no other test asserts a fixed content for — mutating the
        // seeded executive profile and restoring it afterwards would leave the suite broken
        // whenever this test failed halfway.
        var admin      = await ClientForAsync(RoleCode.Admin);
        var templateId = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'ADMINISTRATIVE'");

        var initial = await QueryAsync<short>(
            "SELECT id FROM competency WHERE active ORDER BY number LIMIT 6");
        await admin.PutAsJsonAsync($"/api/positiontemplate/{templateId}/competencies",
            new { competencyIds = initial });

        var (_, vacancyId) = await SeedVacancyAsync(admin, "ADMINISTRATIVE");
        var before = await admin.GetFromJsonAsync<VacancyCompetencyBody[]>(
            $"/api/vacancy/{vacancyId}/competencies");
        Assert.Equal(6, before!.Length);

        var trimmed = await QueryAsync<short>(
            "SELECT id FROM competency WHERE active ORDER BY number LIMIT 2");
        var edit = await admin.PutAsJsonAsync(
            $"/api/positiontemplate/{templateId}/competencies", new { competencyIds = trimmed });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);

        var after = await admin.GetFromJsonAsync<VacancyCompetencyBody[]>(
            $"/api/vacancy/{vacancyId}/competencies");

        Assert.Equal(6, after!.Length);
    }

    [Fact]
    public async Task A_template_with_no_competencies_cannot_start_a_vacancy()
    {
        // It would create a vacancy nobody can evaluate.
        var admin    = await ClientForAsync(RoleCode.Admin);
        var clientId = await CreateClientAsync(admin);

        // A throwaway template, so emptying it cannot affect any other test.
        var templateId = await QuerySingleAsync<short>(
            @"INSERT INTO position_template (code, name)
              VALUES ('TEST_EMPTY_' || substr(replace(gen_random_uuid()::text,'-',''), 1, 8), 'Vacía')
              RETURNING id");

        var response = await admin.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Asistente",
            positionTemplateId = templateId, recruiterId = await AnyRecruiterIdAsync(),
            salaryMin = 5000m, salaryMax = 8000m
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        await ExecuteAsync("UPDATE position_template SET active = false WHERE id = @templateId",
                           new { templateId });
    }

    [Fact]
    public async Task A_vacancy_is_created_from_a_hand_picked_competency_list_without_a_template()
    {
        // V022: la reclutadora elige las competencias al crear; la plantilla ya no hace falta.
        var staff    = await ClientForAsync(RoleCode.Recruiter);
        var clientId = await CreateClientAsync(staff);
        var chosen   = await QueryAsync<short>(
            "SELECT id FROM competency WHERE active ORDER BY number LIMIT 4");

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Asistente",
            // Repetido a propósito: no debe chocar con la PK ni contar dos veces.
            competencyIds = chosen.Append(chosen[0]).ToArray(),
            recruiterId = await AnyRecruiterIdAsync(), salaryMin = 5000m, salaryMax = 8000m
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CreatedBody>();

        var competencies = await staff.GetFromJsonAsync<VacancyCompetencyBody[]>(
            $"/api/vacancy/{created!.Id}/competencies");
        Assert.Equal(chosen.OrderBy(id => id), competencies!.Select(c => c.CompetencyId).OrderBy(id => id));

        // Sin plantilla la vacante tiene que seguir apareciendo: el listado la unía con JOIN.
        var vacancy = await staff.GetFromJsonAsync<VacancyBody>($"/api/vacancy/{created.Id}");
        Assert.Null(vacancy!.PositionTemplateId);
        Assert.Null(vacancy.TemplateName);
        Assert.Equal(4, vacancy.CompetencyCount);
        var list = await staff.GetFromJsonAsync<VacancyBody[]>($"/api/vacancy?clientId={clientId}");
        Assert.Contains(list!, v => v.Id == created.Id);
    }

    [Fact]
    public async Task The_api_rejects_a_vacancy_without_competencies_or_template()
    {
        // Lo frena el DTO, antes de llegar a la base: por eso se afirma sobre el campo del
        // ModelState y no sólo el 400, que la función SQL también devolvería.
        var staff    = await ClientForAsync(RoleCode.Recruiter);
        var clientId = await CreateClientAsync(staff);

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Puesto", competencyIds = Array.Empty<short>(),
            recruiterId = await AnyRecruiterIdAsync(), salaryMin = 5000m, salaryMax = 8000m
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ValidationBody>();
        // Sin `errors` es que el 400 no salió de la validación del modelo.
        Assert.NotNull(body?.Errors);
        Assert.Contains(body!.Errors.Keys,
            key => key.Equals(nameof(VacancyCreateDto.CompetencyIds), StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    // Ni lista ni plantilla: la guarda propia de la función, por si alguien la llama sin el DTO.
    [InlineData("empty", 40001)]
    // Un NULL dentro de la lista no llega por HTTP (no deserializa a short[]); es defensa en
    // profundidad y sólo se alcanza llamando a la función.
    [InlineData("null-element", 40001)]
    // Un id que no existe cae en la misma rama que una competencia retirada.
    [InlineData("unknown", 40401)]
    public async Task The_function_rejects_an_unusable_competency_list_without_inserting(
        string list, int expectedCode)
    {
        short?[] ids = list switch
        {
            "empty"        => [],
            "null-element" => [1, null],
            _              => [32000],
        };

        var staff       = await ClientForAsync(RoleCode.Recruiter);
        var clientId    = await CreateClientAsync(staff);
        var recruiterId = await AnyRecruiterIdAsync();

        var code = await QuerySingleAsync<int>(
            @"SELECT code FROM fn_crud_vacancy('C', p_client_id => @clientId,
                  p_position_name => 'Puesto', p_recruiter_id => @recruiterId,
                  p_salary_min => 5000, p_salary_max => 8000,
                  p_competency_ids => @ids::smallint[])",
            new { clientId, recruiterId, ids });

        Assert.Equal(expectedCode, code);
        Assert.Equal(0, await QuerySingleAsync<int>(
            "SELECT count(*)::int FROM vacancy WHERE client_id = @clientId", new { clientId }));
    }

    [Fact]
    public async Task An_inactive_competency_cannot_start_a_vacancy()
    {
        var staff      = await ClientForAsync(RoleCode.Recruiter);
        var clientId   = await CreateClientAsync(staff);
        // Nombre único y sin limpiar a propósito, como la plantilla vacía de arriba: queda
        // inactiva, así que no entra en los tests que eligen `WHERE active` ni en el rango 1-50.
        var inactiveId = await QuerySingleAsync<short>(
            @"INSERT INTO competency (number, name, definition, category_id, active)
              SELECT (SELECT max(number) + 1 FROM competency),
                     'Retirada ' || substr(replace(gen_random_uuid()::text, '-', ''), 1, 8),
                     'Definición.', cc.id, false
              FROM competency_category cc WHERE cc.name = 'Intelectual'
              RETURNING id");

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Puesto", competencyIds = new[] { inactiveId },
            recruiterId = await AnyRecruiterIdAsync(), salaryMin = 5000m, salaryMax = 8000m
        });

        // El código, no sólo el status: la web decide su mensaje por el 40401.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.NotFound, problem!.ErrorCode);
        Assert.Equal(0, await QuerySingleAsync<int>(
            "SELECT count(*)::int FROM vacancy WHERE client_id = @clientId", new { clientId }));
    }

    [Fact]
    public async Task With_both_a_list_and_a_template_the_list_wins_and_the_template_is_kept()
    {
        // Fija la precedencia: la plantilla queda como referencia, pero se evalúa lo elegido.
        var staff      = await ClientForAsync(RoleCode.Recruiter);
        var clientId   = await CreateClientAsync(staff);
        var templateId = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var chosen     = await QueryAsync<short>(
            "SELECT id FROM competency WHERE active ORDER BY number LIMIT 2");

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Puesto", positionTemplateId = templateId,
            competencyIds = chosen, recruiterId = await AnyRecruiterIdAsync(),
            salaryMin = 5000m, salaryMax = 8000m
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CreatedBody>();
        var vacancy = await staff.GetFromJsonAsync<VacancyBody>($"/api/vacancy/{created!.Id}");
        Assert.Equal(templateId, vacancy!.PositionTemplateId);
        Assert.Equal(2, vacancy.CompetencyCount);
    }

    [Fact]
    public async Task An_empty_list_with_a_template_copies_the_template()
    {
        var staff      = await ClientForAsync(RoleCode.Recruiter);
        var clientId   = await CreateClientAsync(staff);
        var templateId = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var expected   = await QuerySingleAsync<int>(
            @"SELECT count(*)::int FROM position_template_competency ptc
              JOIN competency c ON c.id = ptc.competency_id
              WHERE ptc.position_template_id = @templateId AND c.active", new { templateId });

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Puesto", positionTemplateId = templateId,
            competencyIds = Array.Empty<short>(), recruiterId = await AnyRecruiterIdAsync(),
            salaryMin = 5000m, salaryMax = 8000m
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CreatedBody>();
        var vacancy = await staff.GetFromJsonAsync<VacancyBody>($"/api/vacancy/{created!.Id}");
        Assert.True(expected > 0);
        Assert.Equal(expected, vacancy!.CompetencyCount);
    }

    [Fact]
    public async Task More_than_sixty_competencies_are_rejected_like_in_the_detail_editor()
    {
        var staff    = await ClientForAsync(RoleCode.Recruiter);
        var clientId = await CreateClientAsync(staff);

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Puesto",
            competencyIds = Enumerable.Range(1, 61).Select(n => (short)n).ToArray(),
            recruiterId = await AnyRecruiterIdAsync(), salaryMin = 5000m, salaryMax = 8000m
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ValidationBody>();
        // Sin `errors` es que el 400 no salió de la validación del modelo.
        Assert.NotNull(body?.Errors);
        Assert.Contains(body!.Errors.Keys,
            key => key.Equals(nameof(VacancyCreateDto.CompetencyIds), StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("client")]
    [InlineData("template")]
    [InlineData("recruiter")]
    public async Task An_unknown_reference_is_rejected(string missing)
    {
        var staff      = await ClientForAsync(RoleCode.Recruiter);
        var clientId   = missing == "client" ? 999999 : await CreateClientAsync(staff);
        var templateId = missing == "template"
            ? (short)999
            : await QuerySingleAsync<short>("SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiter  = missing == "recruiter" ? 999999 : await AnyRecruiterIdAsync();

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Puesto", positionTemplateId = templateId, recruiterId = recruiter,
            salaryMin = 5000m, salaryMax = 8000m
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_candidate_cannot_be_assigned_as_the_vacancy_recruiter()
    {
        var staff       = await ClientForAsync(RoleCode.Recruiter);
        var clientId    = await CreateClientAsync(staff);
        var templateId  = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var candidateId = await QuerySingleAsync<int>(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id)
              SELECT 'Cand', @email, 'x', r.id FROM role r WHERE r.code = 'CANDIDATE'
              RETURNING id", new { email = $"c-{Guid.NewGuid():N}@example.com" });

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Puesto",
            positionTemplateId = templateId, recruiterId = candidateId,
            salaryMin = 5000m, salaryMax = 8000m
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_vacancy_is_closed_and_reopened()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var hiredId = await QuerySingleAsync<short>(
            "SELECT id FROM vacancy_close_reason WHERE name = 'Contratado'");

        var closeResponse = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = hiredId, finalSalary = 7000m });
        closeResponse.EnsureSuccessStatusCode();

        var closed = await staff.GetFromJsonAsync<VacancyBody>($"/api/vacancy/{vacancyId}");
        Assert.False(closed!.Open);
        Assert.Equal(hiredId, closed.CloseReasonId);
        Assert.Equal(7000m, closed.FinalSalary);

        var reopenResponse = await staff.PutAsJsonAsync(
            $"/api/vacancy/{vacancyId}/open", new { open = true });
        reopenResponse.EnsureSuccessStatusCode();

        var reopened = await staff.GetFromJsonAsync<VacancyBody>($"/api/vacancy/{vacancyId}");
        Assert.True(reopened!.Open);
        Assert.Null(reopened.CloseReasonId);
        Assert.Null(reopened.FinalSalary);
    }

    [Fact]
    public async Task Closing_without_a_reason_is_rejected()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);

        var response = await staff.PutAsJsonAsync(
            $"/api/vacancy/{vacancyId}/open", new { open = false });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Closing_as_hired_without_a_final_salary_is_rejected()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var hiredId = await QuerySingleAsync<short>(
            "SELECT id FROM vacancy_close_reason WHERE name = 'Contratado'");

        var response = await staff.PutAsJsonAsync(
            $"/api/vacancy/{vacancyId}/open", new { open = false, closeReasonId = hiredId });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Closing_as_desisted_needs_no_final_salary()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var desistedId = await QuerySingleAsync<short>(
            "SELECT id FROM vacancy_close_reason WHERE name = 'Desierto'");

        var response = await staff.PutAsJsonAsync(
            $"/api/vacancy/{vacancyId}/open", new { open = false, closeReasonId = desistedId });
        response.EnsureSuccessStatusCode();

        var closed = await staff.GetFromJsonAsync<VacancyBody>($"/api/vacancy/{vacancyId}");
        Assert.Equal(desistedId, closed!.CloseReasonId);
        Assert.Null(closed.FinalSalary);
    }

    [Fact]
    public async Task Closing_as_desisted_with_a_final_salary_is_rejected()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var desistedId = await QuerySingleAsync<short>(
            "SELECT id FROM vacancy_close_reason WHERE name = 'Desierto'");

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = desistedId, finalSalary = 4000m });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_salary_range_with_max_below_min_is_rejected()
    {
        var staff       = await ClientForAsync(RoleCode.Recruiter);
        var clientId    = await CreateClientAsync(staff);
        var templateId  = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Puesto", positionTemplateId = templateId,
            recruiterId = await AnyRecruiterIdAsync(), salaryMin = 8000m, salaryMax = 5000m
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_missing_salary_range_is_rejected()
    {
        var staff      = await ClientForAsync(RoleCode.Recruiter);
        var clientId   = await CreateClientAsync(staff);
        var templateId = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Puesto", positionTemplateId = templateId,
            recruiterId = await AnyRecruiterIdAsync()
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// The candidate's own view of their process (position and client only) must never carry the
    /// salary range: it is commercial data, not something offered to the person being evaluated.
    /// </summary>
    [Fact]
    public async Task The_candidate_view_of_a_vacancy_never_carries_salary_data()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var dpi = NewValidDpi();

        var enrol = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = dpi, fullName = "Cand Salario", email = $"sal-{Guid.NewGuid():N}@example.com",
            vacancyId
        });
        enrol.EnsureSuccessStatusCode();
        var enrolled = (await enrol.Content.ReadFromJsonAsync<EnrolBody>())!;

        var appUserId = await QuerySingleAsync<int>(
            "SELECT app_user_id FROM candidate WHERE id = @candidateId",
            new { candidateId = enrolled.CandidateId });
        var candidate = _fixture.CreateClientFor(RoleCode.Candidate, appUserId);

        // End-to-end, not a schema probe: proves what the candidate's own client actually
        // receives over the wire, not just that a query happens not to select the columns today.
        var body = await candidate.GetStringAsync("/api/form/applications");
        Assert.DoesNotContain("salary", body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// El filtro tiene tres estados y los tres se prueban, incluido "solo cerradas", que la versión
    /// anterior no podía expresar: era un booleano `onlyOpen` de dos estados.
    ///
    /// La versión anterior de esta prueba pasaba con el bug presente porque consultaba con el nombre
    /// del servidor (`onlyOpen`) y el frontend siempre mandó `open`. ASP.NET descarta en silencio un
    /// parámetro que no liga, así que la lista salía sin filtrar y las tres pestañas de la interfaz
    /// mostraban lo mismo. Cada repositorio estaba de acuerdo consigo mismo y en desacuerdo con el
    /// otro. **El nombre del parámetro es parte del contrato: se prueba tal como lo manda el cliente.**
    /// </summary>
    [Fact]
    public async Task Vacancies_can_be_listed_by_open_closed_or_both()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (clientId, closedId) = await SeedVacancyAsync(staff);

        // La segunda va bajo el MISMO cliente: acotar por clientId es lo que hace que estas
        // aserciones no dependan de lo que otras pruebas hayan dejado en la base compartida.
        var secondResponse = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Jefe de Turno",
            positionTemplateId = await QuerySingleAsync<short>(
                "SELECT id FROM position_template WHERE code = 'EXECUTIVE'"),
            recruiterId = await AnyRecruiterIdAsync(),
            salaryMin = 5000m, salaryMax = 8000m
        });
        secondResponse.EnsureSuccessStatusCode();
        var openId = (await secondResponse.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var closedResponse = await staff.PutAsJsonAsync(
            $"/api/vacancy/{closedId}/open", new { open = false, closeReasonId = (short)2 });
        closedResponse.EnsureSuccessStatusCode();

        var all    = await staff.GetFromJsonAsync<VacancyBody[]>($"/api/vacancy?clientId={clientId}");
        var opened = await staff.GetFromJsonAsync<VacancyBody[]>(
            $"/api/vacancy?clientId={clientId}&open=true");
        var closed = await staff.GetFromJsonAsync<VacancyBody[]>(
            $"/api/vacancy?clientId={clientId}&open=false");

        // Sin filtro viajan las dos.
        Assert.Contains(all!, v => v.Id == openId);
        Assert.Contains(all!, v => v.Id == closedId);

        // open=true deja fuera la cerrada. Afirmar solo que la abierta está no prueba nada: sería
        // cierto igual sin filtrar, que es exactamente como este bug sobrevivió.
        Assert.Contains(opened!, v => v.Id == openId);
        Assert.DoesNotContain(opened!, v => v.Id == closedId);

        // open=false es el caso que antes no existía.
        Assert.Contains(closed!, v => v.Id == closedId);
        Assert.DoesNotContain(closed!, v => v.Id == openId);
    }

    [Fact]
    public async Task A_vacancy_with_applications_cannot_be_deactivated()
    {
        var staff = await ClientForAsync(RoleCode.Admin);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        await SeedApplicationAsync(vacancyId);

        var response = await staff.DeleteAsync($"/api/vacancy/{vacancyId}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Updating_a_vacancy_cannot_change_its_template()
    {
        // The DTO has no template field, so the payload is simply ignored — the competencies
        // were already copied and changing it would name one profile while evaluating another.
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var before = await staff.GetFromJsonAsync<VacancyBody>($"/api/vacancy/{vacancyId}");

        var administrative = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'ADMINISTRATIVE'");
        await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}",
            new { positionName = "Nombre nuevo", positionTemplateId = administrative });

        var after = await staff.GetFromJsonAsync<VacancyBody>($"/api/vacancy/{vacancyId}");

        Assert.Equal("Nombre nuevo", after!.PositionName);
        Assert.Equal(before!.PositionTemplateId, after.PositionTemplateId);
    }

    // ---------------------------------------------------------------- competencies of a vacancy

    [Fact]
    public async Task The_competency_set_of_a_vacancy_is_replaced()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var chosen = await QueryAsync<short>(
            "SELECT id FROM competency WHERE active ORDER BY number LIMIT 6");

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/competencies",
            new { competencyIds = chosen });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var loaded = await staff.GetFromJsonAsync<VacancyCompetencyBody[]>(
            $"/api/vacancy/{vacancyId}/competencies");
        Assert.Equal(6, loaded!.Length);
    }

    [Fact]
    public async Task An_empty_competency_set_is_rejected()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/competencies",
            new { competencyIds = Array.Empty<short>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_scored_competency_cannot_be_dropped_from_the_vacancy()
    {
        // Removing it would silently delete an evaluation the recruiter already recorded.
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var applicationId = await SeedApplicationAsync(vacancyId);

        var scored = await QuerySingleAsync<short>(
            "SELECT competency_id FROM vacancy_competency WHERE vacancy_id = @vacancyId LIMIT 1",
            new { vacancyId });

        await ExecuteAsync(
            @"INSERT INTO application_competency_score (application_id, vacancy_id, competency_id, score)
              VALUES (@applicationId, @vacancyId, @scored, 4)",
            new { applicationId, vacancyId, scored });

        var others = await QueryAsync<short>(
            @"SELECT competency_id FROM vacancy_competency
               WHERE vacancy_id = @vacancyId AND competency_id <> @scored LIMIT 5",
            new { vacancyId, scored });

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/competencies",
            new { competencyIds = others });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        // The listing marks it so the UI can grey it out instead of offering a doomed action.
        var loaded = await staff.GetFromJsonAsync<VacancyCompetencyBody[]>(
            $"/api/vacancy/{vacancyId}/competencies");
        Assert.True(loaded!.Single(c => c.CompetencyId == scored).Scored);
    }

    [Fact]
    public async Task Resending_the_same_competency_set_succeeds_after_a_score_exists()
    {
        // Wiping the set and refilling it trips the foreign key from application_competency_score
        // mid-statement, so this returned 500 on the most ordinary edit there is.
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var applicationId  = await SeedApplicationAsync(vacancyId);

        var current = await QueryAsync<short>(
            "SELECT competency_id FROM vacancy_competency WHERE vacancy_id = @vacancyId",
            new { vacancyId });

        await ExecuteAsync(
            @"INSERT INTO application_competency_score (application_id, vacancy_id, competency_id, score)
              VALUES (@applicationId, @vacancyId, @competencyId, 4)",
            new { applicationId, vacancyId, competencyId = current[0] });

        var resend = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/competencies",
            new { competencyIds = current });
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);

        // Idempotent: the same PUT twice leaves the same state.
        var again = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/competencies",
            new { competencyIds = current });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);

        var after = await staff.GetFromJsonAsync<VacancyCompetencyBody[]>(
            $"/api/vacancy/{vacancyId}/competencies");
        Assert.Equal(current.Length, after!.Length);
    }

    [Fact]
    public async Task Adding_a_competency_to_a_scored_vacancy_succeeds()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var applicationId  = await SeedApplicationAsync(vacancyId);

        var current = await QueryAsync<short>(
            "SELECT competency_id FROM vacancy_competency WHERE vacancy_id = @vacancyId",
            new { vacancyId });

        await ExecuteAsync(
            @"INSERT INTO application_competency_score (application_id, vacancy_id, competency_id, score)
              VALUES (@applicationId, @vacancyId, @competencyId, 5)",
            new { applicationId, vacancyId, competencyId = current[0] });

        var extra = await QuerySingleAsync<short>(
            @"SELECT id FROM competency
               WHERE active AND id <> ALL(@current) ORDER BY number LIMIT 1",
            new { current });

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/competencies",
            new { competencyIds = current.Append(extra).ToArray() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var after = await staff.GetFromJsonAsync<VacancyCompetencyBody[]>(
            $"/api/vacancy/{vacancyId}/competencies");
        Assert.Equal(current.Length + 1, after!.Length);
    }

    // ---------------------------------------------------------------- culture questions

    [Fact]
    public async Task Up_to_three_culture_questions_are_stored_in_order()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
            new { questions = new[] { "Primera.", "Segunda.", "Tercera." } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var stored = await staff.GetFromJsonAsync<CultureQuestionBody[]>(
            $"/api/vacancy/{vacancyId}/culturequestions");

        Assert.Equal(3, stored!.Length);
        Assert.Equal(new short[] { 1, 2, 3 }, stored.Select(q => q.SortOrder).ToArray());
        Assert.Equal("Primera.", stored[0].QuestionText);
    }

    [Fact]
    public async Task A_fourth_culture_question_is_rejected()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
            new { questions = new[] { "a", "b", "c", "d" } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Culture_questions_freeze_once_they_have_answers()
    {
        var staff = await StaffClientAsync();
        var (_, vacancyId) = await SeedVacancyAsync(staff);
        var applicationId = await SeedApplicationAsync(vacancyId);

        await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
            new { questions = new[] { "¿Qué ambiente te funciona mejor?" } });

        var before = await staff.GetFromJsonAsync<CultureQuestionBody[]>(
            $"/api/vacancy/{vacancyId}/culturequestions");
        Assert.Single(before!);
        Assert.False(before![0].Frozen);

        var questionId = await QuerySingleAsync<int>(
            "SELECT id FROM vacancy_culture_question WHERE vacancy_id = @vacancyId", new { vacancyId });

        await ExecuteAsync(
            @"INSERT INTO application_culture_answer
                  (application_id, vacancy_id, vacancy_culture_question_id, answer_text)
              VALUES (@applicationId, @vacancyId, @questionId, 'Una respuesta.')",
            new { applicationId, vacancyId, questionId });

        var after = await staff.GetFromJsonAsync<CultureQuestionBody[]>(
            $"/api/vacancy/{vacancyId}/culturequestions");
        Assert.Single(after!);
        Assert.True(after![0].Frozen);

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
            new { questions = new[] { "Otra pregunta." } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task An_omitted_open_flag_is_rejected_instead_of_closing_the_vacancy()
    {
        // [Required] cannot detect absence on a non-nullable bool: an empty body used to bind
        // to false and close the process without anyone asking for it.
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open", new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var stillOpen = await staff.GetFromJsonAsync<VacancyBody>($"/api/vacancy/{vacancyId}");
        Assert.True(stillOpen!.Open);
    }

    [Fact]
    public async Task A_blank_or_oversized_culture_question_is_rejected()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);

        var blank = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
            new { questions = new[] { "   " } });
        var huge  = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
            new { questions = new[] { new string('x', 600) } });

        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, huge.StatusCode);
    }

    // ---------------------------------------------------------------- not found and reactivation

    [Theory]
    [InlineData("PUT",    "/api/client/999999")]
    [InlineData("DELETE", "/api/client/999999")]
    [InlineData("GET",    "/api/vacancy/999999")]
    [InlineData("PUT",    "/api/vacancy/999999")]
    [InlineData("DELETE", "/api/vacancy/999999")]
    [InlineData("PUT",    "/api/vacancy/999999/open")]
    [InlineData("PUT",    "/api/vacancy/999999/competencies")]
    [InlineData("PUT",    "/api/vacancy/999999/culturequestions")]
    public async Task Acting_on_an_unknown_id_returns_not_found(string method, string url)
    {
        var admin = await ClientForAsync(RoleCode.Admin);

        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method != "GET" && method != "DELETE")
            request.Content = JsonContent.Create(new
            {
                name = "x", open = true, competencyIds = new[] { 1 }, questions = new[] { "x" }
            });

        var response = await admin.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_deactivated_client_is_no_longer_readable_and_can_be_brought_back()
    {
        // Reading it by id while the list hides it would contradict the logical delete; and
        // without reactivation a mistake could only be undone with manual SQL in production.
        var admin = await ClientForAsync(RoleCode.Admin);
        var (clientId, vacancyId) = await SeedVacancyAsync(admin);
        var close = await admin.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = (short)2 });   // 2 = Desierto, seeded in V019
        close.EnsureSuccessStatusCode();

        await admin.DeleteAsync($"/api/client/{clientId}");

        var hidden = await admin.GetAsync($"/api/client/{clientId}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        var restored = await admin.PostAsync($"/api/client/{clientId}/reactivate", content: null);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);

        var readable = await admin.GetAsync($"/api/client/{clientId}");
        Assert.Equal(HttpStatusCode.OK, readable.StatusCode);
    }

    [Fact]
    public async Task A_vacancy_cannot_be_reopened_under_a_retired_client()
    {
        var admin = await ClientForAsync(RoleCode.Admin);
        var (clientId, vacancyId) = await SeedVacancyAsync(admin);

        var close = await admin.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = (short)2 });   // 2 = Desierto, seeded in V019
        close.EnsureSuccessStatusCode();
        await admin.DeleteAsync($"/api/client/{clientId}");

        var response = await admin.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open", new { open = true });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Only_an_admin_deactivates_clients_and_vacancies()
    {
        // Closing is the reversible end of a process; deactivating is not, so it needs Admin.
        var recruiter = await ClientForAsync(RoleCode.Recruiter);
        var (clientId, vacancyId) = await SeedVacancyAsync(recruiter);

        var client  = await recruiter.DeleteAsync($"/api/client/{clientId}");
        var vacancy = await recruiter.DeleteAsync($"/api/vacancy/{vacancyId}");

        Assert.Equal(HttpStatusCode.Forbidden, client.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, vacancy.StatusCode);
    }

    [Fact]
    public async Task A_vacancy_without_applications_is_deactivated()
    {
        var admin = await ClientForAsync(RoleCode.Admin);
        var (_, vacancyId) = await SeedVacancyAsync(admin);

        var response = await admin.DeleteAsync($"/api/vacancy/{vacancyId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var gone = await admin.GetAsync($"/api/vacancy/{vacancyId}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task Listing_respects_the_page_size()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        await SeedVacancyAsync(staff);
        await SeedVacancyAsync(staff);

        var firstPage = await staff.GetFromJsonAsync<VacancyBody[]>("/api/vacancy?page=1&pageSize=1");

        Assert.Single(firstPage!);
    }

    [Fact]
    public async Task An_out_of_range_page_size_is_rejected()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);

        var response = await staff.GetAsync("/api/vacancy?pageSize=5000");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private static string UniqueName() => $"Cliente {Guid.NewGuid():N}"[..24];

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);

        if (method != "GET")
            request.Content = JsonContent.Create(new
            {
                name = "x", competencyIds = new[] { 1 }, questions = new[] { "x" }
            });

        return client.SendAsync(request);
    }

    private async Task<int> AnyRecruiterIdAsync() =>
        await QuerySingleAsync<int>(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id)
              SELECT 'Rec', @email, 'x', r.id FROM role r WHERE r.code = 'RECRUITER'
              RETURNING id", new { email = $"rec-{Guid.NewGuid():N}@example.com" });

    private async Task<int> CreateClientAsync(HttpClient staff)
    {
        var response = await staff.PostAsJsonAsync("/api/client", new { name = UniqueName() });
        return (await response.Content.ReadFromJsonAsync<CreatedBody>())!.Id;
    }

    private async Task<(int ClientId, int VacancyId)> SeedVacancyAsync(
        HttpClient staff, string templateCode = "EXECUTIVE")
    {
        var clientId   = await CreateClientAsync(staff);
        var templateId = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = @templateCode", new { templateCode });

        var response = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Gerente de Operaciones",
            positionTemplateId = templateId, recruiterId = await AnyRecruiterIdAsync(),
            salaryMin = 5000m, salaryMax = 8000m
        });

        var created = await response.Content.ReadFromJsonAsync<CreatedBody>();
        return (clientId, created!.Id);
    }

    private async Task<int> SeedApplicationAsync(int vacancyId) =>
        await QuerySingleAsync<int>(
            @"WITH cand_user AS (
                  INSERT INTO app_user (full_name, email, password_hash, role_id)
                  SELECT 'Cand', 'cand-' || gen_random_uuid() || '@example.com', 'x', r.id
                  FROM role r WHERE r.code = 'CANDIDATE' RETURNING id
              ), new_candidate AS (
                  INSERT INTO candidate (app_user_id, national_id)
                  SELECT cu.id, substr(replace(gen_random_uuid()::text, '-', ''), 1, 13)
                  FROM cand_user cu RETURNING id
              )
              INSERT INTO application (candidate_id, vacancy_id, status_id)
              SELECT nc.id, @vacancyId, s.id
              FROM new_candidate nc, application_status s WHERE s.code = 'INVITED'
              RETURNING id",
            new { vacancyId });



    // ---------------------------------------------------------------- a closed process is closed

    /// <summary>
    /// Cerrar era una promesa de la interfaz, no una guarda: esconder el botón dejaba pasar la
    /// petición directa. Estos tres cubren las escrituras que sí se pueden atar a la vacante.
    /// </summary>
    [Fact]
    public async Task A_closed_vacancy_does_not_change_what_it_evaluates()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);

        var before = await staff.GetFromJsonAsync<VacancyCompetencyBody[]>(
            $"/api/vacancy/{vacancyId}/competencies");

        var close = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = (short)2 });   // 2 = Desierto, seeded in V019
        close.EnsureSuccessStatusCode();

        // Agregar era lo que pasaba sin objeción: sólo las ya calificadas estaban protegidas, y
        // sólo contra el retiro.
        var ids = before!.Select(c => c.CompetencyId).ToList();
        ids.Add(await QuerySingleAsync<short>(
            "SELECT id FROM competency WHERE active AND id <> ALL(@ids) ORDER BY number LIMIT 1",
            new { ids = ids.ToArray() }));

        var response = await staff.PutAsJsonAsync(
            $"/api/vacancy/{vacancyId}/competencies", new { competencyIds = ids });

        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.VacancyClosed, problem!.ErrorCode);

        // La aserción que importa es sobre el estado, no sobre el código: leer con la misma
        // función que se prueba no distinguiría un rechazo de una escritura a medias.
        var stored = await QuerySingleAsync<long>(
            "SELECT count(*) FROM vacancy_competency WHERE vacancy_id = @vacancyId",
            new { vacancyId });
        Assert.Equal(before.Length, stored);
    }

    [Fact]
    public async Task A_closed_vacancy_does_not_change_its_culture_questions()
    {
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, vacancyId) = await SeedVacancyAsync(staff);

        await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
            new { questions = new[] { "¿Qué ambiente te hace rendir?" } });
        var close = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = (short)2 });   // 2 = Desierto, seeded in V019
        close.EnsureSuccessStatusCode();

        var response = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
            new { questions = new[] { "Otra cosa", "Y otra" } });

        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.VacancyClosed, problem!.ErrorCode);

        var stored = await QueryAsync<string>(
            "SELECT question_text FROM vacancy_culture_question WHERE vacancy_id = @vacancyId AND active",
            new { vacancyId });
        Assert.Equal(["¿Qué ambiente te hace rendir?"], stored);
    }

    [Fact]
    public async Task Enrolling_into_a_closed_vacancy_is_told_apart_from_a_deactivated_account()
    {
        // Los dos casos compartían 42201 y ningún cliente podía distinguirlos: la pantalla
        // terminó diciéndole a la reclutadora que reabriera una vacante que estaba abierta.
        var staff = await ClientForAsync(RoleCode.Recruiter);
        var (_, closedVacancy) = await SeedVacancyAsync(staff);
        var close = await staff.PutAsJsonAsync($"/api/vacancy/{closedVacancy}/open",
            new { open = false, closeReasonId = (short)2 });   // 2 = Desierto, seeded in V019
        close.EnsureSuccessStatusCode();

        var intoClosed = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = "1609010060101", fullName = "Persona Uno",
            email = $"uno-{Guid.NewGuid():N}@example.com", vacancyId = closedVacancy
        });
        var closedProblem = await intoClosed.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.VacancyClosed, closedProblem!.ErrorCode);

        // Misma persona, vacante abierta, pero con la cuenta dada de baja.
        var (_, openVacancy) = await SeedVacancyAsync(staff);
        var nationalId = NewValidDpi();
        var email      = $"dos-{Guid.NewGuid():N}@example.com";

        await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId, fullName = "Persona Dos", email, vacancyId = openVacancy
        });
        await ExecuteAsync(
            "UPDATE app_user SET active = false WHERE email = @email", new { email });

        var (_, anotherVacancy) = await SeedVacancyAsync(staff);
        var intoOpen = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId, fullName = "Persona Dos", email, vacancyId = anotherVacancy
        });

        var deactivatedProblem = await intoOpen.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.TargetAccountDeactivated, deactivatedProblem!.ErrorCode);
    }

    private async Task<T[]> QueryAsync<T>(string sql, object? args = null)
    {
        using var connection = _fixture.OpenConnection();
        return (await connection.QueryAsync<T>(sql, args)).ToArray();
    }

    private sealed record CreatedBody(int Id, string Message);
    private sealed record VacancyBody(
        int Id, string PositionName, short? PositionTemplateId, string? TemplateName,
        long CompetencyCount, bool Open,
        decimal SalaryMin, decimal SalaryMax,
        short? CloseReasonId, string? CloseReasonName, decimal? FinalSalary);
    /// <summary>El 400 de validación del modelo: trae los campos, no un errorCode del registro.</summary>
    private sealed record ValidationBody(Dictionary<string, string[]> Errors);
    private sealed record VacancyCompetencyBody(short CompetencyId, short Number, string Name, bool Scored);
    private sealed record CultureQuestionBody(int Id, string QuestionText, short SortOrder, bool Frozen);
}
