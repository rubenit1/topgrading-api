using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Testcontainers.PostgreSql;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

/// <summary>
/// Boots a throwaway PostgreSQL container, applies every migration in <c>db/migration</c>,
/// and exposes an <see cref="HttpClient"/> against the real API host.
///
/// Migrations run here by executing the same .sql files, in the same order, that Flyway runs
/// in production — one source of truth, no container hop in the test loop.
/// </summary>
public sealed class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string TestSigningKey = "integration-tests-signing-key-not-a-secret-32b+";
    private const string Issuer         = "topgrading-api";
    private const string Audience       = "topgrading-web";

    public const string AllowedOrigin = "http://localhost:3000";

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .WithDatabase("topgrading")
        .WithUsername("topgrading")
        .WithPassword("test")
        .Build();

    public string ConnectionString => _db.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        await ApplyMigrationsAsync();
    }

    public new async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await base.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        // UseSetting writes into the host's own configuration, which the minimal hosting model
        // reads while building. Process-wide environment variables would leak this container's
        // connection string and signing key into any other test host in the same process.
        builder.UseSetting("Jwt:Key", TestSigningKey);
        builder.UseSetting("Jwt:Issuer", Issuer);
        builder.UseSetting("Jwt:Audience", Audience);
        builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
        builder.UseSetting("Cors:AllowedOrigins:0", AllowedOrigin);

        // The limiter partitions by IP and this host is shared by the whole collection, so a
        // production-sized budget would make unrelated tests fail depending on execution order.
        // The rate-limiting test spins up its own host with a small budget instead.
        //
        // El número es holgado a propósito y no "suficiente para hoy": con 1000 la suite empezó a
        // devolver 429 al llegar a 365 tests, y el fallo caía en un test de vacantes que no tiene
        // nada que ver con el limitador. Un presupuesto que hay que ir subiendo cada vez que se
        // agregan pruebas es una bomba de tiempo, no un límite.
        builder.UseSetting("RateLimit:AuthPermitLimit", "1000000");
        builder.UseSetting("RateLimit:GlobalPermitLimit", "1000000");

        // A route that exists only in the test host and carries no [Authorize] metadata.
        // It is the only way to prove the fallback policy really denies by default: an unknown
        // URL would return 404 from routing and prove nothing about authorization.
        builder.ConfigureServices(services =>
            services.AddSingleton<IStartupFilter>(new ProbeEndpointStartupFilter()));
    }

    private sealed class ProbeEndpointStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => endpoints.MapGet("/test/probe", () => Results.Ok("reached")));
        };
    }

    /// <summary>Client with no Authorization header — every protected endpoint must reject it.</summary>
    public HttpClient CreateAnonymousClient() => CreateClient();

    /// <summary>Client carrying a valid token for the given role.</summary>
    public HttpClient CreateClientFor(string roleCode, int? userId = null, bool passwordChangeRequired = false)
    {
        var resolvedUserId = userId ?? roleCode switch
        {
            RoleCode.Admin => 1,
            RoleCode.Recruiter => 2,
            RoleCode.Candidate => 3,
            _ => 1
        };

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", IssueToken(roleCode, resolvedUserId, passwordChangeRequired));
        return client;
    }

    private static string IssueToken(string roleCode, int userId, bool passwordChangeRequired)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new(ClaimTypes.Role, roleCode)
        };

        if (passwordChangeRequired)
            claims.Add(new Claim(AppClaim.PasswordChangeRequired, "true"));

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSigningKey)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer:             Issuer,
            audience:           Audience,
            claims:             claims,
            expires:            DateTime.UtcNow.AddMinutes(15),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public NpgsqlConnection OpenConnection()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    private async Task ApplyMigrationsAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();

        foreach (var file in MigrationFiles())
        {
            await using var command = new NpgsqlCommand(await File.ReadAllTextAsync(file), connection);
            await command.ExecuteNonQueryAsync();
        }

        // Seed default fixture users for tests calling CreateClientFor without explicit SeedUserAsync
        await using var seedCmd = new NpgsqlCommand(
            @"INSERT INTO app_user (id, full_name, email, password_hash, role_id)
              OVERRIDING SYSTEM VALUE
              VALUES
                (1, 'Fixture Admin', 'admin@fixture.test', 'x', (SELECT id FROM role WHERE code = 'ADMIN')),
                (2, 'Fixture Recruiter', 'recruiter@fixture.test', 'x', (SELECT id FROM role WHERE code = 'RECRUITER')),
                (3, 'Fixture Candidate', 'candidate@fixture.test', 'x', (SELECT id FROM role WHERE code = 'CANDIDATE'))
              ON CONFLICT (id) DO NOTHING;
              SELECT setval(pg_get_serial_sequence('app_user', 'id'), (SELECT COALESCE(MAX(id), 1) FROM app_user));", connection);
        await seedCmd.ExecuteNonQueryAsync();
    }

    /// <summary>Texto de un script de <c>db/migration</c>, para pruebas que lo re-ejecutan.</summary>
    public static string MigrationScript(string fileName) =>
        File.ReadAllText(Path.Combine(FindMigrationDirectory(), fileName));

    /// <summary>Versioned scripts first (V001, V002, …), then repeatable ones (R__…).</summary>
    private static IEnumerable<string> MigrationFiles()
    {
        var directory = FindMigrationDirectory();
        return Directory.GetFiles(directory, "V*.sql").OrderBy(f => f, StringComparer.Ordinal)
            .Concat(Directory.GetFiles(directory, "R__*.sql").OrderBy(f => f, StringComparer.Ordinal));
    }

    private static string FindMigrationDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "db", "migration");
            if (Directory.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("db/migration not found above " + AppContext.BaseDirectory);
    }
}

[CollectionDefinition(nameof(ApiCollection))]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>;
