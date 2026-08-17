using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

/// <summary>
/// What every integration test class needs: the fixture, a way to reach the database directly,
/// and an authenticated staff caller.
///
/// Reading the tables straight is deliberate — verifying a function with the same function it is
/// testing is circular, and some states (an expired password, a locked account) exist precisely
/// because the API refuses to create them. See "SQL: dónde se permite y dónde no" in CLAUDE.md.
/// </summary>
[Collection(nameof(ApiCollection))]
public abstract class IntegrationTest
{
    protected readonly ApiFixture _fixture;

    protected IntegrationTest(ApiFixture fixture) => _fixture = fixture;

    // ---------------------------------------------------------------- database

    protected async Task ExecuteAsync(string sql, object? args = null)
    {
        using var connection = _fixture.OpenConnection();
        await connection.ExecuteAsync(sql, args);
    }

    protected async Task<T> QuerySingleAsync<T>(string sql, object? args = null)
    {
        using var connection = _fixture.OpenConnection();
        return await connection.QuerySingleAsync<T>(sql, args);
    }

    protected async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? args = null)
    {
        using var connection = _fixture.OpenConnection();
        return (await connection.QueryAsync<T>(sql, args)).ToList();
    }

    // ---------------------------------------------------------------- callers

    /// <summary>
    /// A staff account of its own per test. Sharing one would make the audit assertions depend on
    /// what else ran first, and this collection shares a single database.
    /// </summary>
    protected async Task<int> SeedUserAsync(string roleCode) =>
        await QuerySingleAsync<int>(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id)
              SELECT 'Staff', @email, 'x', r.id FROM role r WHERE r.code = @roleCode
              RETURNING id",
            new { email = $"staff-{Guid.NewGuid():N}@example.com", roleCode });

    protected async Task<HttpClient> ClientForAsync(string roleCode) =>
        _fixture.CreateClientFor(roleCode, await SeedUserAsync(roleCode));

    protected Task<HttpClient> StaffClientAsync() => ClientForAsync(RoleCode.Recruiter);

    // ---------------------------------------------------------------- process fixtures

    /// <summary>
    /// A client and an open vacancy on the Executive template. Its own client every time: two
    /// tests sharing one would make each depend on what the other did to it.
    /// </summary>
    protected async Task<int> SeedVacancyAsync(HttpClient staff)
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
            clientId, positionName = "Gerente", positionTemplateId = templateId, recruiterId,
            salaryMin = 5000m, salaryMax = 8000m
        });
        Assert.Equal(HttpStatusCode.Created, vacancy.StatusCode);

        return (await vacancy.Content.ReadFromJsonAsync<CreatedBody>())!.Id;
    }

    private static int _dpiSeq = 10000000;

    public static string NewValidDpi()
    {
        while (true)
        {
            var seq = System.Threading.Interlocked.Increment(ref _dpiSeq);
            var correlativo = $"{seq:D8}";
            var sum = 0;
            for (var i = 0; i < 8; i++)
            {
                sum += (correlativo[i] - '0') * (i + 2);
            }
            var checkDigit = sum % 11;
            if (checkDigit == 10) continue;
            return $"{correlativo}{checkDigit}0101";
        }
    }

    /// <summary>Enrols a new candidate into an existing vacancy and returns their application.</summary>
    protected async Task<int> EnrolCandidateAsync(
        HttpClient staff, int vacancyId, string fullName = "Ana López")
    {
        var enrolled = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = NewValidDpi(),
            fullName,
            email = $"cand-{Guid.NewGuid():N}@example.com",
            vacancyId
        });
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);

        return (await enrolled.Content.ReadFromJsonAsync<EnrolBody>())!.ApplicationId;
    }

    /// <summary>
    /// Marks the form as sent. Written straight to the table because the states the evaluation
    /// and the Snapshot need come from the candidate's own progress, not from a staff endpoint.
    /// </summary>
    protected Task SubmitAsync(int applicationId, string statusCode = "INTERVIEWING") =>
        ExecuteAsync(
            @"UPDATE application SET submitted_at = now(),
                  status_id = (SELECT id FROM application_status WHERE code = @statusCode)
               WHERE id = @applicationId", new { applicationId, statusCode });

    /// <summary>The problem+json body: every error carries its registry code.</summary>
    protected sealed record ProblemBody(int Status, int ErrorCode);

    protected sealed record CreatedBody(int Id, string Message);
    protected sealed record EnrolBody(int CandidateId, int ApplicationId);
}
