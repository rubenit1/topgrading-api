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

    /// <summary>The problem+json body: every error carries its registry code.</summary>
    protected sealed record ProblemBody(int Status, int ErrorCode);
}
