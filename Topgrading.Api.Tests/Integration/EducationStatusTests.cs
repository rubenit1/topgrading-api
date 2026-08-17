using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.DTOs.PositionTemplate;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class EducationStatusTests : IntegrationTest
{
    public EducationStatusTests(ApiFixture fixture) : base(fixture) { }

    private sealed record StatusRow(string Name, bool NeedsTerm, short SortOrder);

    [Fact]
    public void Education_status_catalogue_contains_the_four_required_statuses()
    {
        // Columns are aliased rather than left to Dapper's underscore matching. That setting is a
        // static configured while the API host is built, so a raw-SQL test that never creates a
        // client binds needs_term to false whenever it happens to run before any test that does —
        // green in a full suite, red on its own, and silently asserting nothing either way.
        using var connection = _fixture.OpenConnection();

        var statuses = connection.Query<StatusRow>(
            """
            SELECT name AS "Name", needs_term AS "NeedsTerm", sort_order AS "SortOrder"
              FROM education_status
             WHERE name = ANY(@seeded)
             ORDER BY sort_order
            """,
            new { seeded = new[] { "Cursando", "En pausa", "Pensum cerrado", "Finalizada" } }).ToList();

        // Bound to the seeded names, not count(*): the database is shared across all test classes.
        Assert.Equal(
            new[] { "Cursando", "En pausa", "Pensum cerrado", "Finalizada" },
            statuses.Select(s => s.Name));

        // Only the two in-flight statuses ask how far along the studies are.
        Assert.Equal(new[] { true, true, false, false }, statuses.Select(s => s.NeedsTerm));
        Assert.Equal(new short[] { 1, 2, 3, 4 }, statuses.Select(s => s.SortOrder));
    }

    [Fact]
    public void Education_level_status_mapping_matches_business_rules()
    {
        using var connection = _fixture.OpenConnection();

        // Diversificado (level 1) must have Cursando, En pausa, Finalizada (NO Pensum cerrado)
        var diversificadoStatuses = connection.Query<string>(
            @"SELECT es.name
                FROM education_level_status els
                JOIN education_status es ON es.id = els.education_status_id
                JOIN education_level el ON el.id = els.education_level_id
               WHERE el.name = 'Diversificado'
               ORDER BY es.sort_order").ToList();

        Assert.Equal(new[] { "Cursando", "En pausa", "Finalizada" }, diversificadoStatuses);

        // Licenciatura (level 2) has all 4
        var licenciaturaStatuses = connection.Query<string>(
            @"SELECT es.name
                FROM education_level_status els
                JOIN education_status es ON es.id = els.education_status_id
                JOIN education_level el ON el.id = els.education_level_id
               WHERE el.name = 'Licenciatura'
               ORDER BY es.sort_order").ToList();

        Assert.Equal(new[] { "Cursando", "En pausa", "Pensum cerrado", "Finalizada" }, licenciaturaStatuses);

        // Every university level has all 4 — only school has no pensum to close.
        foreach (var level in new[] { "Maestría", "Posgrado" })
        {
            var statuses = connection.Query<string>(
                @"SELECT es.name
                    FROM education_level_status els
                    JOIN education_status es ON es.id = els.education_status_id
                    JOIN education_level el ON el.id = els.education_level_id
                   WHERE el.name = @level
                   ORDER BY es.sort_order", new { level }).ToList();

            Assert.Equal(new[] { "Cursando", "En pausa", "Pensum cerrado", "Finalizada" }, statuses);
        }
    }

    [Fact]
    public async Task Candidate_and_staff_can_query_level_statuses_endpoint()
    {
        var candidate = _fixture.CreateClientFor(RoleCode.Candidate);
        var recruiter = _fixture.CreateClientFor(RoleCode.Recruiter);

        // All mappings
        var allRes = await candidate.GetAsync("/api/catalog/education-levels/statuses");
        Assert.Equal(HttpStatusCode.OK, allRes.StatusCode);
        var allMappings = await allRes.Content.ReadFromJsonAsync<EducationLevelStatusDto[]>();
        Assert.NotNull(allMappings);

        // Derived, so adding a level does not send someone hunting for a stale literal.
        using var connection = _fixture.OpenConnection();
        var mappingCount = await connection.QuerySingleAsync<int>("SELECT count(*) FROM education_level_status");
        Assert.Equal(mappingCount, allMappings.Length);

        // Single level (Diversificado = id 1)
        var divRes = await recruiter.GetAsync("/api/catalog/education-levels/1/statuses");
        Assert.Equal(HttpStatusCode.OK, divRes.StatusCode);
        var divMappings = await divRes.Content.ReadFromJsonAsync<EducationLevelStatusDto[]>();
        Assert.NotNull(divMappings);
        Assert.Equal(3, divMappings.Length);
        Assert.DoesNotContain(divMappings, m => m.StatusName == "Pensum cerrado");
    }

    [Fact]
    public async Task Anonymous_callers_cannot_query_level_statuses()
    {
        var anon = _fixture.CreateAnonymousClient();
        var response = await anon.GetAsync("/api/catalog/education-levels/statuses");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
