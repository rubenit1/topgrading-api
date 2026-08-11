using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Dapper;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

/// <summary>
/// Phase 0 gate: the pipeline denies by default, the health probe is open, the password-change
/// lock is enforced by the server, and the schema/seed match what the documents promise.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class FoundationTests
{
    private readonly ApiFixture _fixture;

    public FoundationTests(ApiFixture fixture) => _fixture = fixture;

    // ---------------------------------------------------------------- pipeline

    [Fact]
    public async Task Health_is_reachable_without_a_token()
    {
        var response = await _fixture.CreateAnonymousClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Endpoint_without_authorize_attribute_still_demands_a_token()
    {
        // The fallback policy is what makes "forgot to add [Authorize]" a non-event.
        var response = await _fixture.CreateAnonymousClient().GetAsync("/test/probe");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Endpoint_without_authorize_attribute_admits_a_valid_token()
    {
        var response = await _fixture.CreateClientFor(RoleCode.Recruiter).GetAsync("/test/probe");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Security_headers_are_present()
    {
        var response = await _fixture.CreateAnonymousClient().GetAsync("/health");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY",    response.Headers.GetValues("X-Frame-Options").Single());
    }

    [Theory]
    [InlineData("/healthz")]                      // neighbour of an allowed path
    [InlineData("/health/detailed")]              // sub-route of an allowed path
    [InlineData("/api/auth/change-passwordX")]    // prefix of an allowed path
    public async Task Password_change_lock_uses_exact_paths_not_prefixes(string path)
    {
        // A prefix match would exempt future sub-routes without anyone noticing.
        var client = _fixture.CreateClientFor(RoleCode.Candidate, passwordChangeRequired: true);

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Errors_are_returned_as_problem_json()
    {
        // The whole frontend error contract (§10.2) rests on this content type.
        var response = await _fixture.CreateAnonymousClient().GetAsync("/test/probe");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Cors_allows_the_configured_origin_and_rejects_others()
    {
        var client = _fixture.CreateAnonymousClient();

        var allowed = new HttpRequestMessage(HttpMethod.Get, "/health");
        allowed.Headers.Add("Origin", ApiFixture.AllowedOrigin);
        var allowedResponse = await client.SendAsync(allowed);

        Assert.True(allowedResponse.Headers.Contains("Access-Control-Allow-Origin"));

        var foreign = new HttpRequestMessage(HttpMethod.Get, "/health");
        foreign.Headers.Add("Origin", "https://evil.example");
        var foreignResponse = await client.SendAsync(foreign);

        Assert.False(foreignResponse.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Anonymous_surface_is_rate_limited()
    {
        // Own host, own limiter: exhausting the budget here must not starve the other tests,
        // which share the collection fixture and also call /health.
        using var host = _fixture.WithWebHostBuilder(builder =>
            builder.UseSetting("RateLimit:AuthPermitLimit", "3"));
        var client = host.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 5; attempt++)
            statuses.Add((await client.GetAsync("/health")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, statuses[0]);
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }

    [Fact]
    public async Task Password_change_claim_blocks_every_endpoint_but_the_allowed_ones()
    {
        var client = _fixture.CreateClientFor(RoleCode.Candidate, passwordChangeRequired: true);

        var blocked = await client.GetAsync("/test/probe");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);

        var problem = await blocked.Content.ReadFromJsonAsync<ProblemPayload>();
        Assert.Equal(ErrorCode.PasswordChangeRequired, problem?.ErrorCode);

        // The escape hatches stay reachable, otherwise the user could never recover.
        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task Health_stays_open_for_a_normal_token()
    {
        var response = await _fixture.CreateClientFor(RoleCode.Recruiter).GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---------------------------------------------------------------- schema & seed

    [Fact]
    public void Migrations_create_the_tables_the_domain_depends_on()
    {
        // Naming the tables beats counting them: a count breaks on every migration and
        // says nothing about which table went missing.
        using var connection = _fixture.OpenConnection();

        var tables = connection.Query<string>(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'")
            .ToHashSet();

        string[] expected =
        [
            "app_user", "role", "refresh_token", "password_reset_token", "credential_delivery",
            "audit_event", "competency", "competency_category", "competency_question",
            "trainability", "position_template", "position_template_competency",
            "client", "vacancy", "vacancy_competency", "vacancy_culture_question",
            "candidate", "application", "application_status",
            "education", "education_level", "job", "leaving_reason", "supervisor_rating",
            "job_interview", "application_competency_score", "application_competency_answer",
            "application_culture_answer", "application_evaluation", "application_flag", "flag_type"
        ];

        Assert.Empty(expected.Except(tables));
    }

    [Fact]
    public void Seed_loads_the_fifty_competencies_in_their_six_categories()
    {
        using var connection = _fixture.OpenConnection();

        // Scoped to the seeded numbering: catalogue tests in this collection add competencies.
        Assert.Equal(50, connection.QuerySingle<int>(
            "SELECT count(*) FROM competency WHERE number BETWEEN 1 AND 50"));

        var perCategory = connection.Query<(string Name, long Total)>(
            @"SELECT cc.name, count(*) AS total
                FROM competency c
                JOIN competency_category cc ON cc.id = c.category_id
               WHERE c.number BETWEEN 1 AND 50
               GROUP BY cc.name, cc.sort_order
               ORDER BY cc.sort_order").ToList();

        Assert.Equal(
            new[] { 12L, 8L, 11L, 9L, 4L, 6L },
            perCategory.Select(x => x.Total).ToArray());
    }

    [Fact]
    public void Executive_template_carries_its_twenty_nine_competencies()
    {
        using var connection = _fixture.OpenConnection();

        // Scoped to the seeded numbering: catalogue tests attach their own competencies here.
        var total = connection.QuerySingle<int>(
            @"SELECT count(*)
                FROM position_template_competency ptc
                JOIN position_template pt ON pt.id = ptc.position_template_id
                JOIN competency c ON c.id = ptc.competency_id
               WHERE pt.code = 'EXECUTIVE' AND c.number BETWEEN 1 AND 50");

        Assert.Equal(29, total);
    }

    [Fact]
    public void Workflow_states_match_the_functional_spec()
    {
        using var connection = _fixture.OpenConnection();

        var codes = connection.Query<string>(
            "SELECT code FROM application_status ORDER BY sort_order").ToArray();

        Assert.Equal(
            new[] { "INVITED", "FILLING", "COMPLETED", "INTERVIEWING",
                    "EVALUATED", "PRESENTED", "ACCEPTED", "REJECTED" },
            codes);
    }

    private sealed record ProblemPayload(
        [property: JsonPropertyName("status")]    int Status,
        [property: JsonPropertyName("title")]     string Title,
        [property: JsonPropertyName("errorCode")] int ErrorCode);
}
