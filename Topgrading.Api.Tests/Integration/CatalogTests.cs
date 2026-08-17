using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class CatalogTests : IntegrationTest
{
    public CatalogTests(ApiFixture fixture) : base(fixture) { }

    // ---------------------------------------------------------------- access control

    [Fact]
    public async Task Anonymous_callers_cannot_read_the_catalogue()
    {
        var response = await _fixture.CreateAnonymousClient().GetAsync("/api/competency");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_candidate_cannot_read_internal_catalogues()
    {
        var client = _fixture.CreateClientFor(RoleCode.Candidate);

        var competencies = await client.GetAsync("/api/competency");
        var templates    = await client.GetAsync("/api/positiontemplate");
        var internalList = await client.GetAsync("/api/catalog/APPLICATION_STATUS");

        Assert.Equal(HttpStatusCode.Forbidden, competencies.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, templates.StatusCode);
        // An internal list is answered as unknown rather than forbidden: confirming it exists
        // tells the candidate what the internal surface looks like.
        Assert.Equal(HttpStatusCode.NotFound, internalList.StatusCode);
    }

    [Theory]
    [InlineData("LEAVING_REASON")]
    [InlineData("EDUCATION_LEVEL")]
    [InlineData("SUPERVISOR_RATING")]
    [InlineData("UNIVERSITY")]
    [InlineData("EDUCATION_STATUS")]
    public async Task A_candidate_reads_the_catalogues_their_own_form_needs(string name)
    {
        // These are fields of the professional history the candidate fills in themselves. The
        // rating scale included: the candidate is the one who answers how their supervisor would
        // have rated them, so the labels are that field's options, not internal information.
        var response = await _fixture.CreateClientFor(RoleCode.Candidate).GetAsync($"/api/catalog/{name}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_rating_scale_the_candidate_reads_carries_its_labels_and_colours()
    {
        // Without the label the wizard would render bare codes; without the colour the Snapshot
        // and this list would disagree about what a 5 looks like.
        var items = await _fixture
            .CreateClientFor(RoleCode.Candidate)
            .GetFromJsonAsync<CatalogItemBody[]>("/api/catalog/SUPERVISOR_RATING");

        var excellent = Assert.Single(items!.Where(item => item.Code == "5"));
        Assert.Equal("Excelente", excellent.Name);
        Assert.Equal("#2E7D32", excellent.Extra);
    }

    [Fact]
    public async Task Every_rating_colour_can_carry_readable_text()
    {
        // The rating code is printed on top of its own colour, on a sheet that gets posted to a
        // client company. Three of the seeded colours could not reach 4.5:1 against black or
        // white, so the label was unreadable whichever ink the renderer chose.
        var items = await _fixture
            .CreateClientFor(RoleCode.Recruiter)
            .GetFromJsonAsync<CatalogItemBody[]>("/api/catalog/SUPERVISOR_RATING");

        foreach (var rating in items!)
        {
            var best = BestContrast(rating.Extra!);
            Assert.True(best >= 4.5, $"{rating.Code} ({rating.Extra}) only reaches {best:0.00}:1");
        }
    }

    /// <summary>The better of the two inks, per WCAG 2.2 relative luminance.</summary>
    private static double BestContrast(string hex)
    {
        var value = hex.TrimStart('#');

        double Channel(int start)
        {
            var srgb = Convert.ToInt32(value.Substring(start, 2), 16) / 255.0;
            return srgb <= 0.03928 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        var luminance = 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);

        static double Ratio(double a, double b) => (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);

        return Math.Max(Ratio(luminance, 0.0405), Ratio(luminance, 0.9647));
    }

    [Theory]
    [InlineData("POST",   "/api/competency")]
    [InlineData("PUT",    "/api/competency/1")]
    [InlineData("DELETE", "/api/competency/1")]
    [InlineData("POST",   "/api/competency/1/reactivate")]
    [InlineData("POST",   "/api/competency/1/questions")]
    [InlineData("PUT",    "/api/competency/questions/1")]
    [InlineData("DELETE", "/api/competency/questions/1")]
    [InlineData("PUT",    "/api/positiontemplate/1")]
    [InlineData("PUT",    "/api/positiontemplate/1/competencies")]
    public async Task Every_write_endpoint_refuses_a_recruiter_and_an_anonymous_caller(
        string method, string url)
    {
        var recruiter = await SendAsync(_fixture.CreateClientFor(RoleCode.Recruiter), method, url);
        var anonymous = await SendAsync(_fixture.CreateAnonymousClient(), method, url);

        Assert.Equal(HttpStatusCode.Forbidden, recruiter.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url)
        {
            // Enough of a body that authorization, not model binding, is what rejects the call.
            Content = JsonContent.Create(new { name = "x", questionText = "x", competencyIds = new[] { 1 } })
        };

        return client.SendAsync(request);
    }

    [Fact]
    public async Task A_recruiter_reads_but_cannot_modify_the_catalogue()
    {
        var client = _fixture.CreateClientFor(RoleCode.Recruiter);

        var read = await client.GetAsync("/api/competency");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        var create = await client.PostAsJsonAsync("/api/competency", new
        {
            number = 900, name = "Nueva", definition = "X", categoryName = "Intelectual"
        });
        var deactivate = await client.DeleteAsync("/api/competency/1");

        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deactivate.StatusCode);
    }

    // ---------------------------------------------------------------- reads

    [Fact]
    public async Task The_catalogue_ships_with_the_fifty_seeded_competencies()
    {
        var client = _fixture.CreateClientFor(RoleCode.Recruiter);

        var competencies = await client.GetFromJsonAsync<CompetencyBody[]>("/api/competency");

        // Other tests in this collection add competencies, so assert on the seeded range rather
        // than the total: a count would make this pass or fail by execution order.
        var seeded = competencies!.Where(c => c.Number is >= 1 and <= 50).ToArray();
        Assert.Equal(50, seeded.Length);
        Assert.Equal(Enumerable.Range(1, 50).Select(n => (short)n), seeded.Select(c => c.Number));
        Assert.All(seeded, c => Assert.True(c.Active));
    }

    [Fact]
    public async Task The_three_templates_are_listed_with_the_executive_profile_loaded()
    {
        var client = _fixture.CreateClientFor(RoleCode.Recruiter);

        var templates = await client.GetFromJsonAsync<TemplateBody[]>("/api/positiontemplate");
        Assert.Equal(3, templates!.Length);

        // Only the executive profile is asserted: the other two are written by the template
        // tests in this same collection, so their contents depend on execution order.
        var executive = templates.Single(t => t.TemplateCode == "EXECUTIVE");

        var competencies = await client.GetFromJsonAsync<TemplateCompetencyBody[]>(
            $"/api/positiontemplate/{executive.Id}/competencies");

        // Scoped to the seeded numbering: other tests in this collection attach their own
        // competencies to templates, so a raw count would depend on execution order.
        var seeded = competencies!.Where(c => c.Number is >= 1 and <= 50).ToArray();
        Assert.Equal(29, seeded.Length);
    }

    [Theory]
    [InlineData("LEAVING_REASON", 5)]
    [InlineData("SUPERVISOR_RATING", 6)]
    [InlineData("EDUCATION_LEVEL", 4)]   // Diversificado, Licenciatura, Maestría, Posgrado
    [InlineData("APPLICATION_STATUS", 8)]
    [InlineData("COMPETENCY_CATEGORY", 6)]
    [InlineData("TRAINABILITY", 3)]
    public async Task Lookup_catalogues_return_their_seeded_rows(string name, int expected)
    {
        var client = _fixture.CreateClientFor(RoleCode.Recruiter);

        var items = await client.GetFromJsonAsync<CatalogItemBody[]>($"/api/catalog/{name}");

        Assert.Equal(expected, items!.Length);
    }

    [Fact]
    public async Task An_unknown_catalogue_name_is_rejected()
    {
        // The name reaches a SQL function, so only the known list is accepted.
        var client = _fixture.CreateClientFor(RoleCode.Recruiter);

        var response = await client.GetAsync("/api/catalog/DROP_TABLE");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_competency_returns_not_found()
    {
        var client = _fixture.CreateClientFor(RoleCode.Recruiter);

        var response = await client.GetAsync("/api/competency/9999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------------------------------------------------------------- writes

    [Fact]
    public async Task Admin_creates_a_competency()
    {
        var admin  = await AdminClientAsync();
        var number = await NextFreeNumberAsync();

        var response = await admin.PostAsJsonAsync("/api/competency", new
        {
            number,
            name         = "Competencia Propia",
            definition   = "Definición de prueba.",
            categoryName = "Gestión",
            trainabilityCode = "EASY"
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task A_duplicate_competency_number_is_rejected()
    {
        var admin = await AdminClientAsync();

        var response = await admin.PostAsJsonAsync("/api/competency", new
        {
            number = 1, name = "Choque", definition = "X", categoryName = "Intelectual"
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.Duplicate, problem!.ErrorCode);
    }

    [Fact]
    public async Task An_unknown_category_is_rejected()
    {
        var admin  = await AdminClientAsync();
        var number = await NextFreeNumberAsync();

        var response = await admin.PostAsJsonAsync("/api/competency", new
        {
            number, name = "Sin Categoría", definition = "X", categoryName = "NoExiste"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_invalid_payload_is_rejected()
    {
        var admin = await AdminClientAsync();

        var response = await admin.PostAsJsonAsync("/api/competency", new
        {
            number = 0, name = "", definition = "", categoryName = ""
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Admin_updates_a_competency_definition()
    {
        var admin = await AdminClientAsync();
        var id    = await SeedCompetencyAsync();

        var response = await admin.PutAsJsonAsync($"/api/competency/{id}",
            new { definition = "Definición corregida." });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var stored = await QuerySingleAsync<string>(
            "SELECT definition FROM competency WHERE id = @id", new { id });
        Assert.Equal("Definición corregida.", stored);
    }

    [Fact]
    public async Task Updating_an_unknown_competency_returns_not_found()
    {
        var admin = await AdminClientAsync();

        var response = await admin.PutAsJsonAsync("/api/competency/9999", new { name = "X" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------------------------------------------------------------- deactivation

    [Fact]
    public async Task Deactivating_a_competency_preserves_historical_scores()
    {
        // This is the reason deletion is logical: an evaluation already scored must keep
        // resolving its competency long after the catalogue retires it.
        var admin = await AdminClientAsync();
        var id    = await SeedCompetencyAsync();
        var applicationId = await SeedScoredApplicationAsync(id);

        // Retiring is only allowed once no open vacancy still evaluates it.
        await ExecuteAsync(
            @"UPDATE vacancy SET open = false WHERE id =
                  (SELECT vacancy_id FROM application WHERE id = @applicationId)",
            new { applicationId });

        var response = await admin.DeleteAsync($"/api/competency/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var score = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM application_competency_score
               WHERE application_id = @applicationId AND competency_id = @id",
            new { applicationId, id });
        Assert.Equal(1, score);

        var stillResolves = await QuerySingleAsync<string>(
            @"SELECT c.name FROM application_competency_score s
                JOIN competency c ON c.id = s.competency_id
               WHERE s.application_id = @applicationId",
            new { applicationId });
        Assert.False(string.IsNullOrEmpty(stillResolves));
    }

    [Fact]
    public async Task A_deactivated_competency_leaves_the_default_listing_and_the_templates()
    {
        var admin = await AdminClientAsync();
        var id    = await SeedCompetencyAsync();

        await ExecuteAsync(
            @"INSERT INTO position_template_competency (position_template_id, competency_id)
              SELECT pt.id, @id FROM position_template pt WHERE pt.code = 'SUPERVISORY'",
            new { id });

        var deactivated = await admin.DeleteAsync($"/api/competency/{id}");
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        var listed = await admin.GetFromJsonAsync<CompetencyBody[]>("/api/competency");
        Assert.DoesNotContain(listed!, c => c.Id == id);

        var withInactive = await admin.GetFromJsonAsync<CompetencyBody[]>(
            "/api/competency?includeInactive=true");
        Assert.Contains(withInactive!, c => c.Id == id && !c.Active);

        // It disappears from the template listing but its membership row survives, so a
        // reactivation restores the configuration instead of destroying it.
        var templateId = await TemplateIdAsync("SUPERVISORY");
        var visible = await admin.GetFromJsonAsync<TemplateCompetencyBody[]>(
            $"/api/positiontemplate/{templateId}/competencies");
        Assert.DoesNotContain(visible!, c => c.CompetencyId == id);

        var membership = await QuerySingleAsync<int>(
            "SELECT count(*) FROM position_template_competency WHERE competency_id = @id", new { id });
        Assert.Equal(1, membership);
    }

    [Fact]
    public async Task A_scored_competency_can_no_longer_be_renumbered()
    {
        // The number is the identifier Assertive uses in its own files; changing it once scores
        // exist would relabel that history retroactively.
        var admin = await AdminClientAsync();
        var id    = await SeedCompetencyAsync();
        await SeedScoredApplicationAsync(id);

        var response = await admin.PutAsJsonAsync($"/api/competency/{id}",
            new { number = await NextFreeNumberAsync() });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        // Everything else about it stays editable.
        var rename = await admin.PutAsJsonAsync($"/api/competency/{id}", new { name = "Renombrada" });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
    }

    [Fact]
    public async Task A_competency_still_used_by_an_open_vacancy_cannot_be_retired()
    {
        // Retiring it would drop it from the catalogue the evaluation form is built from,
        // leaving that evaluation impossible to finish.
        var admin = await AdminClientAsync();
        var id    = await SeedCompetencyAsync();
        await SeedScoredApplicationAsync(id);   // creates an open vacancy that evaluates it

        var response = await admin.DeleteAsync($"/api/competency/{id}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        var stillActive = await QuerySingleAsync<bool>(
            "SELECT active FROM competency WHERE id = @id", new { id });
        Assert.True(stillActive);
    }

    [Fact]
    public async Task Reactivating_restores_the_template_configuration_intact()
    {
        // Deactivation must not destroy template membership: a mistaken retirement would
        // otherwise wipe the profile of all three templates with no way back.
        var admin      = await AdminClientAsync();
        var id         = await SeedCompetencyAsync();
        var templateId = await TemplateIdAsync("EXECUTIVE");

        await ExecuteAsync(
            @"INSERT INTO position_template_competency (position_template_id, competency_id)
              VALUES (@templateId, @id)", new { templateId, id });

        await admin.DeleteAsync($"/api/competency/{id}");

        var whileRetired = await admin.GetFromJsonAsync<TemplateCompetencyBody[]>(
            $"/api/positiontemplate/{templateId}/competencies");
        Assert.DoesNotContain(whileRetired!, c => c.CompetencyId == id);

        // The membership row survived, so bringing it back restores the configuration exactly.
        var reactivate = await admin.PostAsync($"/api/competency/{id}/reactivate", content: null);
        Assert.Equal(HttpStatusCode.OK, reactivate.StatusCode);

        var restored = await admin.GetFromJsonAsync<TemplateCompetencyBody[]>(
            $"/api/positiontemplate/{templateId}/competencies");
        Assert.Contains(restored!, c => c.CompetencyId == id);
    }

    [Fact]
    public async Task Reactivating_an_active_competency_returns_not_found()
    {
        var admin = await AdminClientAsync();
        var id    = await SeedCompetencyAsync();

        var response = await admin.PostAsync($"/api/competency/{id}/reactivate", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Concurrent_template_edits_do_not_merge_into_a_set_nobody_chose()
    {
        var admin      = await AdminClientAsync();
        var templateId = await TemplateIdAsync("ADMINISTRATIVE");

        var first  = await QueryAsync<short>(
            "SELECT id FROM competency WHERE active ORDER BY number LIMIT 3");
        var second = await QueryAsync<short>(
            "SELECT id FROM competency WHERE active ORDER BY number DESC LIMIT 4");

        await Task.WhenAll(
            admin.PutAsJsonAsync($"/api/positiontemplate/{templateId}/competencies",
                new { competencyIds = first }),
            admin.PutAsJsonAsync($"/api/positiontemplate/{templateId}/competencies",
                new { competencyIds = second }));

        var total = await QuerySingleAsync<int>(
            "SELECT count(*) FROM position_template_competency WHERE position_template_id = @templateId",
            new { templateId });

        // One of the two lists wins whole. Without serialisation the result is their union.
        Assert.True(total is 3 or 4, $"expected one list to win, found {total} rows");
    }

    // ---------------------------------------------------------------- question bank

    [Fact]
    public async Task Questions_are_appended_in_order_and_listed_per_competency()
    {
        var admin = await AdminClientAsync();
        var id    = await SeedCompetencyAsync();

        await admin.PostAsJsonAsync($"/api/competency/{id}/questions",
            new { questionText = "Primera pregunta conductual." });
        await admin.PostAsJsonAsync($"/api/competency/{id}/questions",
            new { questionText = "Segunda pregunta conductual." });

        var questions = await admin.GetFromJsonAsync<QuestionBody[]>($"/api/competency/{id}/questions");

        Assert.Equal(2, questions!.Length);
        Assert.Equal(new short[] { 1, 2 }, questions.Select(q => q.SortOrder).ToArray());

        // The count is derived, not stored, so it tracks the bank automatically.
        var competency = await admin.GetFromJsonAsync<CompetencyBody>($"/api/competency/{id}");
        Assert.Equal(2, competency!.QuestionCount);
    }

    [Fact]
    public async Task Adding_a_question_to_an_unknown_competency_returns_not_found()
    {
        var admin = await AdminClientAsync();

        var response = await admin.PostAsJsonAsync("/api/competency/9999/questions",
            new { questionText = "Pregunta huérfana." });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_deactivated_question_disappears_from_the_bank()
    {
        var admin = await AdminClientAsync();
        var id    = await SeedCompetencyAsync();

        var created = await admin.PostAsJsonAsync($"/api/competency/{id}/questions",
            new { questionText = "Pregunta a retirar." });
        var questionId = (await created.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var response = await admin.DeleteAsync($"/api/competency/questions/{questionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var remaining = await admin.GetFromJsonAsync<QuestionBody[]>($"/api/competency/{id}/questions");
        Assert.Empty(remaining!);
    }

    // ---------------------------------------------------------------- templates

    [Fact]
    public async Task Admin_replaces_the_competency_set_of_a_template()
    {
        var admin      = await AdminClientAsync();
        var templateId = await TemplateIdAsync("ADMINISTRATIVE");

        var chosen = await QueryAsync<short>(
            "SELECT id FROM competency WHERE active ORDER BY number LIMIT 5");

        var response = await admin.PutAsJsonAsync(
            $"/api/positiontemplate/{templateId}/competencies", new { competencyIds = chosen });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var loaded = await admin.GetFromJsonAsync<TemplateCompetencyBody[]>(
            $"/api/positiontemplate/{templateId}/competencies");
        Assert.Equal(5, loaded!.Length);
    }

    [Fact]
    public async Task Setting_the_same_list_twice_is_idempotent()
    {
        var admin      = await AdminClientAsync();
        var templateId = await TemplateIdAsync("SUPERVISORY");
        var chosen     = await QueryAsync<short>(
            "SELECT id FROM competency WHERE active ORDER BY number LIMIT 4");

        // Repeating ids inside a single request is what exercises the deduplication; sending
        // the same list twice would be idempotent under any implementation and prove nothing.
        var withDuplicates = chosen.Concat(chosen).ToArray();

        var response = await admin.PutAsJsonAsync(
            $"/api/positiontemplate/{templateId}/competencies",
            new { competencyIds = withDuplicates });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var total = await QuerySingleAsync<int>(
            "SELECT count(*) FROM position_template_competency WHERE position_template_id = @templateId",
            new { templateId });

        Assert.Equal(4, total);
    }

    [Fact]
    public async Task A_list_containing_an_unknown_competency_is_rejected_whole()
    {
        // Partially applying the list would leave a template nobody asked for.
        var admin      = await AdminClientAsync();
        var templateId = await TemplateIdAsync("ADMINISTRATIVE");
        var before     = await QuerySingleAsync<int>(
            "SELECT count(*) FROM position_template_competency WHERE position_template_id = @templateId",
            new { templateId });

        var response = await admin.PutAsJsonAsync(
            $"/api/positiontemplate/{templateId}/competencies",
            new { competencyIds = new short[] { 1, 9999 } });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var after = await QuerySingleAsync<int>(
            "SELECT count(*) FROM position_template_competency WHERE position_template_id = @templateId",
            new { templateId });
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task An_empty_competency_list_is_rejected()
    {
        // A template that preloads nothing would silently produce empty vacancies.
        var admin      = await AdminClientAsync();
        var templateId = await TemplateIdAsync("SUPERVISORY");

        var response = await admin.PutAsJsonAsync(
            $"/api/positiontemplate/{templateId}/competencies",
            new { competencyIds = Array.Empty<short>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<HttpClient> AdminClientAsync()
    {
        using var connection = _fixture.OpenConnection();
        var adminId = await connection.QuerySingleAsync<int>(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id, must_change_password)
              SELECT 'Catalog Admin', @email, 'x', r.id, false FROM role r WHERE r.code = 'ADMIN'
              RETURNING id",
            new { email = $"cat-admin-{Guid.NewGuid():N}@example.com" });

        return _fixture.CreateClientFor(RoleCode.Admin, adminId);
    }

    private async Task<short> NextFreeNumberAsync() =>
        await QuerySingleAsync<short>("SELECT (max(number) + 1)::smallint FROM competency");

    private async Task<short> SeedCompetencyAsync()
    {
        using var connection = _fixture.OpenConnection();
        return await connection.QuerySingleAsync<short>(
            @"INSERT INTO competency (number, name, definition, category_id)
              SELECT (SELECT max(number) + 1 FROM competency), @name, 'Definición.', cc.id
              FROM competency_category cc WHERE cc.name = 'Intelectual'
              RETURNING id",
            new { name = $"Temporal {Guid.NewGuid():N}"[..20] });
    }

    /// <summary>Builds the minimum chain client → vacancy → candidate → application → score.</summary>
    private async Task<int> SeedScoredApplicationAsync(short competencyId)
    {
        using var connection = _fixture.OpenConnection();
        return await connection.QuerySingleAsync<int>(
            @"WITH new_client AS (
                  INSERT INTO client (name) VALUES ('Cliente ' || gen_random_uuid()) RETURNING id
              ), recruiter AS (
                  INSERT INTO app_user (full_name, email, password_hash, role_id)
                  SELECT 'Rec', 'rec-' || gen_random_uuid() || '@example.com', 'x', r.id
                  FROM role r WHERE r.code = 'RECRUITER' RETURNING id
              ), new_vacancy AS (
                  INSERT INTO vacancy (client_id, position_name, position_template_id, recruiter_id,
                                       salary_min, salary_max)
                  SELECT nc.id, 'Puesto', pt.id, rec.id, 5000, 8000
                  FROM new_client nc, recruiter rec, position_template pt WHERE pt.code = 'EXECUTIVE'
                  RETURNING id
              ), vac_comp AS (
                  INSERT INTO vacancy_competency (vacancy_id, competency_id)
                  SELECT nv.id, @competencyId FROM new_vacancy nv RETURNING vacancy_id
              ), cand_user AS (
                  INSERT INTO app_user (full_name, email, password_hash, role_id)
                  SELECT 'Cand', 'cand-' || gen_random_uuid() || '@example.com', 'x', r.id
                  FROM role r WHERE r.code = 'CANDIDATE' RETURNING id
              ), new_candidate AS (
                  INSERT INTO candidate (app_user_id, national_id)
                  SELECT cu.id, substr(replace(gen_random_uuid()::text, '-', ''), 1, 13)
                  FROM cand_user cu RETURNING id
              ), new_application AS (
                  INSERT INTO application (candidate_id, vacancy_id, status_id)
                  SELECT ncand.id, nv.id, s.id
                  FROM new_candidate ncand, new_vacancy nv, application_status s
                  WHERE s.code = 'EVALUATED' RETURNING id, vacancy_id
              )
              INSERT INTO application_competency_score (application_id, vacancy_id, competency_id, score)
              SELECT na.id, na.vacancy_id, @competencyId, 4 FROM new_application na, vac_comp
              RETURNING application_id",
            new { competencyId });
    }

    private async Task<short> TemplateIdAsync(string code) =>
        await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = @code", new { code });



    private async Task<T[]> QueryAsync<T>(string sql, object? args = null)
    {
        using var connection = _fixture.OpenConnection();
        return (await connection.QueryAsync<T>(sql, args)).ToArray();
    }

    private sealed record CompetencyBody(short Id, short Number, string Name, long QuestionCount, bool Active);
    private sealed record QuestionBody(short Id, string QuestionText, short SortOrder);
    private sealed record TemplateBody(short Id, string TemplateCode, string Name, long CompetencyCount);
    private sealed record TemplateCompetencyBody(short CompetencyId, short Number, string Name);
    private sealed record CatalogItemBody(string Code, string Name, string? Extra);
    private sealed record CreatedBody(short Id, string Message);
}
