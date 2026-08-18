using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class UserTests : IntegrationTest
{
    public UserTests(ApiFixture fixture) : base(fixture) { }

    // ---------------------------------------------------------------- access control

    [Fact]
    public async Task Anonymous_callers_are_rejected()
    {
        var response = await _fixture.CreateAnonymousClient().GetAsync("/api/user");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(RoleCode.Recruiter)]
    [InlineData(RoleCode.Candidate)]
    public async Task Only_an_admin_may_manage_users(string roleCode)
    {
        var client = _fixture.CreateClientFor(roleCode);

        var list   = await client.GetAsync("/api/user");
        var create = await client.PostAsJsonAsync("/api/user", new
        {
            fullName = "X", email = "x@example.com", roleCode = RoleCode.Recruiter
        });

        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }

    [Fact]
    public async Task A_recruiter_cannot_reset_another_users_password()
    {
        // The security review flagged this as an escalation path: staff resets are admin-only.
        var target = await SeedUserAsync(RoleCode.Admin);

        var response = await _fixture.CreateClientFor(RoleCode.Recruiter)
            .PostAsync($"/api/user/{target}/reset-password", content: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---------------------------------------------------------------- CRUD

    [Fact]
    public async Task Admin_creates_a_user_without_ever_exposing_the_password()
    {
        var admin = await AdminClientAsync();
        var email = $"new-{Guid.NewGuid():N}@example.com";

        var response = await admin.PostAsJsonAsync("/api/user", new
        {
            fullName = "Nueva Reclutadora", email, roleCode = RoleCode.Recruiter
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        Assert.Equal(new[] { "id", "message" }, await PropertyNamesAsync(response));

        // Created accounts must change the generated password and it must expire on its own.
        var row = await QuerySingleAsync<(bool MustChange, DateTime? Expires)>(
            "SELECT must_change_password, password_expires_at FROM app_user WHERE email = @email",
            new { email });

        Assert.True(row.MustChange);
        Assert.NotNull(row.Expires);
    }

    [Fact]
    public async Task A_duplicate_email_is_rejected_with_the_registry_code()
    {
        var admin = await AdminClientAsync();
        var email = $"dup-{Guid.NewGuid():N}@example.com";
        var body  = new { fullName = "Uno", email, roleCode = RoleCode.Recruiter };

        await admin.PostAsJsonAsync("/api/user", body);
        var second = await admin.PostAsJsonAsync("/api/user", body);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var problem = await second.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.DuplicateEmail, problem!.ErrorCode);
    }

    [Fact]
    public async Task Creating_a_candidate_through_this_endpoint_is_refused()
    {
        // Candidates carry a DPI and an application; they are created by the candidate flow.
        var admin = await AdminClientAsync();

        var response = await admin.PostAsJsonAsync("/api/user", new
        {
            fullName = "Candidato", email = $"c-{Guid.NewGuid():N}@example.com",
            roleCode = RoleCode.Candidate
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Admin_reads_a_user_by_id()
    {
        var admin  = await AdminClientAsync();
        var target = await SeedUserAsync(RoleCode.Recruiter);

        var response = await admin.GetAsync($"/api/user/{target}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var user = await response.Content.ReadFromJsonAsync<UserBody>();
        Assert.Equal(target, user!.Id);
        Assert.Equal(RoleCode.Recruiter, user.RoleCode);
    }

    // ---------------------------------------------------------------- update

    [Fact]
    public async Task Admin_updates_name_and_email()
    {
        var admin  = await AdminClientAsync();
        var target = await SeedUserAsync(RoleCode.Recruiter);
        var email  = $"updated-{Guid.NewGuid():N}@example.com";

        var response = await admin.PutAsJsonAsync($"/api/user/{target}",
            new { fullName = "Nombre Corregido", email });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var row = await QuerySingleAsync<(string FullName, string Email)>(
            "SELECT full_name, email FROM app_user WHERE id = @target", new { target });
        Assert.Equal("Nombre Corregido", row.FullName);
        Assert.Equal(email, row.Email);
    }

    [Fact]
    public async Task Updating_a_candidate_never_turns_it_into_staff()
    {
        // The role is optional precisely so fixing a candidate's name cannot promote the account.
        var admin     = await AdminClientAsync();
        var candidate = await SeedUserAsync(RoleCode.Candidate);

        var response = await admin.PutAsJsonAsync($"/api/user/{candidate}", new
        {
            fullName = "Candidato Corregido",
            email    = $"cand-{Guid.NewGuid():N}@example.com",
            roleCode = RoleCode.Recruiter
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        var role = await QuerySingleAsync<string>(
            @"SELECT r.code FROM app_user u JOIN role r ON r.id = u.role_id WHERE u.id = @candidate",
            new { candidate });
        Assert.Equal(RoleCode.Candidate, role);
    }

    [Fact]
    public async Task An_admin_cannot_change_their_own_role()
    {
        // A sole admin demoting themselves locks everyone out of user management for good.
        var adminId = await SeedUserAsync(RoleCode.Admin);
        var admin   = _fixture.CreateClientFor(RoleCode.Admin, adminId);

        var response = await admin.PutAsJsonAsync($"/api/user/{adminId}", new
        {
            fullName = "Yo Mismo",
            email    = $"self-{Guid.NewGuid():N}@example.com",
            roleCode = RoleCode.Recruiter
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Changing_a_role_revokes_the_old_sessions()
    {
        // An unexpired access token would keep the previous privileges alive for up to 30 min.
        var admin  = await AdminClientAsync();
        var target = await SeedUserAsync(RoleCode.Recruiter);
        await ExecuteAsync(
            @"INSERT INTO refresh_token (app_user_id, family_id, token_hash, expires_at)
              VALUES (@target, 3, @hash, now() + interval '1 day')",
            new { target, hash = Guid.NewGuid().ToString("N") });

        var response = await admin.PutAsJsonAsync($"/api/user/{target}", new
        {
            fullName = "Ahora Admin",
            email    = $"promoted-{Guid.NewGuid():N}@example.com",
            roleCode = RoleCode.Admin
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var live = await QuerySingleAsync<int>(
            "SELECT count(*) FROM refresh_token WHERE app_user_id = @target AND revoked_at IS NULL",
            new { target });
        Assert.Equal(0, live);
    }

    [Fact]
    public async Task Updating_an_unknown_user_returns_not_found()
    {
        var admin = await AdminClientAsync();

        var response = await admin.PutAsJsonAsync("/api/user/999999",
            new { fullName = "Nadie", email = "nadie@example.com" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Updating_to_an_existing_email_is_rejected()
    {
        var admin  = await AdminClientAsync();
        var first  = await SeedUserAsync(RoleCode.Recruiter);
        var second = await SeedUserAsync(RoleCode.Recruiter);

        var taken = await QuerySingleAsync<string>(
            "SELECT email FROM app_user WHERE id = @first", new { first });

        var response = await admin.PutAsJsonAsync($"/api/user/{second}",
            new { fullName = "Choque", email = taken });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task An_invalid_update_payload_is_rejected()
    {
        var admin  = await AdminClientAsync();
        var target = await SeedUserAsync(RoleCode.Recruiter);

        var response = await admin.PutAsJsonAsync($"/api/user/{target}",
            new { fullName = "", email = "not-an-email" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Resetting_an_unknown_user_returns_not_found()
    {
        var admin = await AdminClientAsync();

        var response = await admin.PostAsync("/api/user/999999/reset-password", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_user_returns_not_found()
    {
        var admin = await AdminClientAsync();

        var response = await admin.GetAsync("/api/user/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task An_admin_cannot_deactivate_their_own_account()
    {
        var adminId = await SeedUserAsync(RoleCode.Admin);
        var admin   = _fixture.CreateClientFor(RoleCode.Admin, adminId);

        var response = await admin.DeleteAsync($"/api/user/{adminId}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Deactivating_a_user_kills_their_sessions()
    {
        var admin  = await AdminClientAsync();
        var target = await SeedUserAsync(RoleCode.Recruiter);
        await ExecuteAsync(
            @"INSERT INTO refresh_token (app_user_id, family_id, token_hash, expires_at)
              VALUES (@target, 1, @hash, now() + interval '1 day')",
            new { target, hash = Guid.NewGuid().ToString("N") });

        var response = await admin.DeleteAsync($"/api/user/{target}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var live = await QuerySingleAsync<int>(
            "SELECT count(*) FROM refresh_token WHERE app_user_id = @target AND revoked_at IS NULL",
            new { target });

        Assert.Equal(0, live);
    }

    // ---------------------------------------------------------------- admin reset

    [Fact]
    public async Task Admin_reset_forces_a_password_change_and_revokes_sessions()
    {
        var admin  = await AdminClientAsync();
        var target = await SeedUserAsync(RoleCode.Recruiter, mustChange: false);
        await ExecuteAsync(
            @"INSERT INTO refresh_token (app_user_id, family_id, token_hash, expires_at)
              VALUES (@target, 2, @hash, now() + interval '1 day')",
            new { target, hash = Guid.NewGuid().ToString("N") });

        var response = await admin.PostAsync($"/api/user/{target}/reset-password", content: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal(new[] { "message" }, await PropertyNamesAsync(response));

        var row = await QuerySingleAsync<(bool MustChange, DateTime? Expires)>(
            "SELECT must_change_password, password_expires_at FROM app_user WHERE id = @target",
            new { target });
        Assert.True(row.MustChange);
        Assert.NotNull(row.Expires);

        var live = await QuerySingleAsync<int>(
            "SELECT count(*) FROM refresh_token WHERE app_user_id = @target AND revoked_at IS NULL",
            new { target });
        Assert.Equal(0, live);

        var delivered = await QuerySingleAsync<int>(
            "SELECT count(*) FROM credential_delivery WHERE app_user_id = @target", new { target });
        Assert.True(delivered > 0);
    }

    [Fact]
    public async Task Admin_actions_are_written_to_the_audit_trail()
    {
        var adminId = await SeedUserAsync(RoleCode.Admin);
        var admin   = _fixture.CreateClientFor(RoleCode.Admin, adminId);

        var created = await admin.PostAsJsonAsync("/api/user", new
        {
            fullName = "Auditada", email = $"a-{Guid.NewGuid():N}@example.com",
            roleCode = RoleCode.Recruiter
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // Filtered by actor: an unfiltered count would pass on events written by other tests.
        var audited = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action AND app_user_id = @adminId",
            new { action = AuditAction.UserCreated, adminId });

        Assert.Equal(1, audited);
    }

    // ---------------------------------------------------------------- recruiter options

    [Fact]
    public async Task A_recruiter_can_read_the_list_of_recruiters_to_assign_a_vacancy()
    {
        // The only read of this controller open to all staff. Without it a recruiter cannot
        // create a process and say who runs it unless an admin is around.
        var staff = await StaffClientAsync();
        var mine  = await SeedUserAsync(RoleCode.Recruiter);

        var options = await staff.GetFromJsonAsync<OptionBody[]>("/api/user/recruiters");

        Assert.Contains(options!, option => option.Id == mine);
        Assert.All(options!, option => Assert.False(string.IsNullOrWhiteSpace(option.FullName)));
    }

    [Fact]
    public async Task The_recruiter_list_carries_nothing_but_a_name()
    {
        // Assigning a process does not require seeing an account's e-mail or its login history.
        var staff = await StaffClientAsync();
        var admin = await SeedUserAsync(RoleCode.Admin);

        var body = await (await staff.GetAsync("/api/user/recruiters")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("email", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lastLoginAt", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mustChangePassword", body, StringComparison.OrdinalIgnoreCase);

        // Admins run vacancies through recruiters; they are not options themselves.
        var options = await staff.GetFromJsonAsync<OptionBody[]>("/api/user/recruiters");
        Assert.DoesNotContain(options!, option => option.Id == admin);
    }

    [Fact]
    public async Task A_candidate_cannot_read_the_recruiter_list()
    {
        var candidate = _fixture.CreateClientFor(RoleCode.Candidate);

        var response = await candidate.GetAsync("/api/user/recruiters");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_recruiter_list_needs_a_token()
    {
        var response = await _fixture.CreateAnonymousClient().GetAsync("/api/user/recruiters");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_deactivated_recruiter_stops_being_offered()
    {
        var staff   = await StaffClientAsync();
        var retired = await SeedUserAsync(RoleCode.Recruiter);
        await ExecuteAsync("UPDATE app_user SET active = false WHERE id = @retired", new { retired });

        var options = await staff.GetFromJsonAsync<OptionBody[]>("/api/user/recruiters");

        Assert.DoesNotContain(options!, option => option.Id == retired);
    }

    private sealed record OptionBody(int Id, string FullName);

    // ---------------------------------------------------------------- helpers

    private async Task<HttpClient> AdminClientAsync() =>
        _fixture.CreateClientFor(RoleCode.Admin, await SeedUserAsync(RoleCode.Admin));

    private async Task<int> SeedUserAsync(string roleCode, bool mustChange = false)
    {
        using var connection = _fixture.OpenConnection();
        return await connection.QuerySingleAsync<int>(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id, must_change_password)
              SELECT 'Seed User', @email, @hash, r.id, @mustChange FROM role r WHERE r.code = @roleCode
              RETURNING id",
            new { email = $"seed-{Guid.NewGuid():N}@example.com", roleCode, mustChange,
                  hash = BCrypt.Net.BCrypt.HashPassword("Correct-Horse-9") });
    }

    /// <summary>The response must carry exactly these fields — a leaked credential would add one.</summary>
    private static async Task<string[]> PropertyNamesAsync(HttpResponseMessage response)
    {
        using var document = System.Text.Json.JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        return document.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray();
    }



    private sealed record UserBody(int Id, string FullName, string Email, string RoleCode);
}
