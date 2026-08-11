using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

[Collection(nameof(ApiCollection))]
public sealed class AuthTests
{
    private const string Password = "Correct-Horse-9";

    private readonly ApiFixture _fixture;

    public AuthTests(ApiFixture fixture) => _fixture = fixture;

    // ---------------------------------------------------------------- login

    [Fact]
    public async Task Login_returns_an_access_token_and_sets_the_refresh_cookie()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter);
        var client = _fixture.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<LoginBody>();
        Assert.False(string.IsNullOrWhiteSpace(body!.AccessToken));
        Assert.Equal(RoleCode.Recruiter, body.Role);

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("__Host-refresh_token=", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_never_returns_the_refresh_token_in_the_body()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter);
        var client = _fixture.CreateAnonymousClient();

        var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        var raw      = await response.Content.ReadAsStringAsync();

        // Asserting on the word "refresh" would pass even if the token leaked, since the value
        // is random. Compare against the actual cookie value.
        Assert.DoesNotContain(ExtractRefreshCookie(response), raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_account_return_the_same_generic_error()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter);
        var client = _fixture.CreateAnonymousClient();

        var wrong   = await client.PostAsJsonAsync(
            "/api/auth/login", new { email, password = "wrong-password" });
        var unknown = await client.PostAsJsonAsync(
            "/api/auth/login", new { email = "nobody@example.com", password = Password });

        // Distinguishing the two would turn login into a registered-account oracle.
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);

        var a = await wrong.Content.ReadFromJsonAsync<ProblemBody>();
        var b = await unknown.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.InvalidCredentials, a!.ErrorCode);
        Assert.Equal(ErrorCode.InvalidCredentials, b!.ErrorCode);
    }

    [Fact]
    public async Task An_empty_password_is_a_payload_error_not_an_auth_error()
    {
        // 400 here is correct and leaks nothing: it happens whether or not the account exists.
        var email  = await SeedUserAsync(RoleCode.Recruiter);
        var client = _fixture.CreateAnonymousClient();

        var known   = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "" });
        var unknown = await client.PostAsJsonAsync(
            "/api/auth/login", new { email = "nobody@example.com", password = "" });

        Assert.Equal(HttpStatusCode.BadRequest, known.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Inactive_account_cannot_log_in()
    {
        var email = await SeedUserAsync(RoleCode.Recruiter);
        await ExecuteAsync("UPDATE app_user SET active = false WHERE email = @email", new { email });

        var response = await _fixture.CreateAnonymousClient()
            .PostAsJsonAsync("/api/auth/login", new { email, password = Password });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Expired_generated_password_is_rejected()
    {
        var email = await SeedUserAsync(RoleCode.Candidate);
        await ExecuteAsync(
            "UPDATE app_user SET password_expires_at = now() - interval '1 hour' WHERE email = @email",
            new { email });

        var response = await _fixture.CreateAnonymousClient()
            .PostAsJsonAsync("/api/auth/login", new { email, password = Password });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Repeated_failures_lock_the_account_even_with_the_right_password()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter);
        var client = _fixture.CreateAnonymousClient();

        for (var attempt = 0; attempt < 5; attempt++)
            await client.PostAsJsonAsync("/api/auth/login", new { email, password = "nope" });

        // The lockout lives in the database, so it holds regardless of the in-memory limiter.
        var locked = await QuerySingleAsync<DateTime?>(
            "SELECT locked_until FROM app_user WHERE email = @email", new { email });
        Assert.NotNull(locked);

        var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------------------------------------------------------------- refresh

    [Fact]
    public async Task Refresh_rotates_the_token_and_the_old_one_stops_working()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter);
        var client = _fixture.CreateAnonymousClient();

        var login   = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        var first   = ExtractRefreshCookie(login);

        var refresh = await PostWithCookieAsync(client, "/api/auth/refresh", first);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var second = ExtractRefreshCookie(refresh);
        Assert.NotEqual(first, second);

        // Replaying the rotated token is the signal of theft: the family must die.
        var replay = await PostWithCookieAsync(client, "/api/auth/refresh", first);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        var stillValid = await PostWithCookieAsync(client, "/api/auth/refresh", second);
        Assert.Equal(HttpStatusCode.Unauthorized, stillValid.StatusCode);

        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });
        var reuse  = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action AND app_user_id = @userId",
            new { action = AuditAction.RefreshReuseDetected, userId });

        // Two replays above, and each one is a genuine reuse: the first token was rotated, and
        // the second was revoked with the rest of the family by that first replay.
        Assert.Equal(2, reuse);
    }

    [Fact]
    public async Task Refresh_without_a_cookie_is_rejected()
    {
        var response = await _fixture.CreateAnonymousClient()
            .PostAsync("/api/auth/refresh", content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_restamps_the_password_change_claim_from_the_database()
    {
        // Copying the claim from the previous token would silently disable the first-login lock.
        var email  = await SeedUserAsync(RoleCode.Candidate, mustChange: false);
        var client = _fixture.CreateAnonymousClient();

        var login  = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        var cookie = ExtractRefreshCookie(login);

        await ExecuteAsync(
            "UPDATE app_user SET must_change_password = true WHERE email = @email", new { email });

        var refresh = await PostWithCookieAsync(client, "/api/auth/refresh", cookie);
        var body    = await refresh.Content.ReadFromJsonAsync<LoginBody>();

        Assert.True(body!.MustChangePassword);
    }

    [Fact]
    public async Task Concurrent_rotations_of_the_same_token_leave_a_single_live_session()
    {
        // Without FOR UPDATE both requests read revoked_at IS NULL, both rotate, and a replayed
        // stolen token goes undetected — the exact case reuse detection exists for.
        var email  = await SeedUserAsync(RoleCode.Recruiter);
        var client = _fixture.CreateAnonymousClient();

        var login  = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        var cookie = ExtractRefreshCookie(login);

        var both = await Task.WhenAll(
            PostWithCookieAsync(client, "/api/auth/refresh", cookie),
            PostWithCookieAsync(client, "/api/auth/refresh", cookie));

        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.OK));

        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });
        var live   = await QuerySingleAsync<int>(
            "SELECT count(*) FROM refresh_token WHERE app_user_id = @userId AND revoked_at IS NULL",
            new { userId });

        Assert.True(live <= 1, $"expected at most one live token, found {live}");
    }

    [Fact]
    public async Task Refresh_stops_working_once_the_generated_password_expires()
    {
        // Otherwise a candidate who logged in inside the 72 h window could rotate forever and
        // the expiry would be decorative.
        var email  = await SeedUserAsync(RoleCode.Candidate);
        var client = _fixture.CreateAnonymousClient();

        var login  = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        var cookie = ExtractRefreshCookie(login);

        await ExecuteAsync(
            "UPDATE app_user SET password_expires_at = now() - interval '1 minute' WHERE email = @email",
            new { email });

        var refresh = await PostWithCookieAsync(client, "/api/auth/refresh", cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    // ---------------------------------------------------------------- logout

    [Fact]
    public async Task Logout_revokes_the_sessions_and_clears_the_cookie()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter);
        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });
        var client = _fixture.CreateAnonymousClient();

        var login  = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        var cookie = ExtractRefreshCookie(login);

        var logout = await _fixture.CreateClientFor(RoleCode.Recruiter, userId)
            .PostAsync("/api/auth/logout", content: null);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        // The deletion must carry Secure and Path=/, or the browser rejects it for a __Host- cookie.
        var setCookie = Assert.Single(logout.Headers.GetValues("Set-Cookie"));
        Assert.Contains("__Host-refresh_token=", setCookie);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", setCookie, StringComparison.OrdinalIgnoreCase);

        var live = await QuerySingleAsync<int>(
            "SELECT count(*) FROM refresh_token WHERE app_user_id = @userId AND revoked_at IS NULL",
            new { userId });
        Assert.Equal(0, live);

        var afterLogout = await PostWithCookieAsync(client, "/api/auth/refresh", cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    [Fact]
    public async Task Logout_requires_authentication()
    {
        var response = await _fixture.CreateAnonymousClient().PostAsync("/api/auth/logout", content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------------------------------------------------------------- first-login lock

    [Fact]
    public async Task The_password_lock_blocks_real_endpoints_and_clears_after_the_change()
    {
        var email  = await SeedUserAsync(RoleCode.Admin, mustChange: true);
        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });

        var locked = _fixture.CreateClientFor(RoleCode.Admin, userId, passwordChangeRequired: true);

        // A real business endpoint, not the test probe: this is what the lock exists to stop.
        var blocked = await locked.GetAsync("/api/user");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);

        var problem = await blocked.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.PasswordChangeRequired, problem!.ErrorCode);

        var changed = await locked.PostAsJsonAsync("/api/auth/change-password",
            new { currentPassword = Password, newPassword = "Brand-New-Pass-1" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        // The flag is gone in the database, so the next token will not carry the claim.
        var stillFlagged = await QuerySingleAsync<bool>(
            "SELECT must_change_password FROM app_user WHERE id = @userId", new { userId });
        Assert.False(stillFlagged);
    }

    // ---------------------------------------------------------------- password change

    [Fact]
    public async Task Changing_the_password_revokes_every_session()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter, mustChange: false);
        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });
        var client = _fixture.CreateAnonymousClient();

        var login  = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        var cookie = ExtractRefreshCookie(login);

        var authed = _fixture.CreateClientFor(RoleCode.Recruiter, userId);
        var change = await authed.PostAsJsonAsync("/api/auth/change-password",
            new { currentPassword = Password, newPassword = "A-New-Password-1" });

        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        // A stolen session must not outlive the change meant to cut it off.
        var afterChange = await PostWithCookieAsync(client, "/api/auth/refresh", cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, afterChange.StatusCode);
    }

    [Fact]
    public async Task Changing_the_password_requires_the_current_one()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter, mustChange: false);
        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });

        var response = await _fixture.CreateClientFor(RoleCode.Recruiter, userId)
            .PostAsJsonAsync("/api/auth/change-password",
                new { currentPassword = "not-it", newPassword = "A-New-Password-1" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_new_password_cannot_repeat_the_current_one()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter, mustChange: false);
        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });

        var response = await _fixture.CreateClientFor(RoleCode.Recruiter, userId)
            .PostAsJsonAsync("/api/auth/change-password",
                new { currentPassword = Password, newPassword = Password });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.WeakPassword, problem!.ErrorCode);
    }

    [Fact]
    public async Task A_common_password_is_rejected()
    {
        var email  = await SeedUserAsync(RoleCode.Recruiter, mustChange: false);
        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });

        var response = await _fixture.CreateClientFor(RoleCode.Recruiter, userId)
            .PostAsJsonAsync("/api/auth/change-password",
                new { currentPassword = Password, newPassword = "1234567890" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.WeakPassword, problem!.ErrorCode);
    }

    // ---------------------------------------------------------------- self-service reset

    [Fact]
    public async Task Forgot_password_answers_the_same_for_known_and_unknown_addresses()
    {
        var email  = await SeedUserAsync(RoleCode.Candidate);
        var client = _fixture.CreateAnonymousClient();

        var known   = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email });
        var unknown = await client.PostAsJsonAsync(
            "/api/auth/forgot-password", new { email = "nobody@example.com" });

        Assert.Equal(unknown.StatusCode, known.StatusCode);
        Assert.Equal(
            await unknown.Content.ReadAsStringAsync(),
            await known.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_reset_token_works_once_and_only_once()
    {
        var email = await SeedUserAsync(RoleCode.Candidate);
        await _fixture.CreateAnonymousClient()
            .PostAsJsonAsync("/api/auth/forgot-password", new { email });

        // The raw token only exists in the e-mail; the test drives the flow through the hash
        // by issuing a known token directly.
        var token     = "integration-reset-token";
        var tokenHash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });
        await ExecuteAsync(
            @"INSERT INTO password_reset_token (app_user_id, token_hash, expires_at)
              VALUES (@userId, @tokenHash, now() + interval '1 hour')",
            new { userId, tokenHash });

        var client = _fixture.CreateAnonymousClient();
        var first  = await client.PostAsJsonAsync("/api/auth/reset-password",
            new { token, newPassword = "Reset-Password-1" });
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);

        var second = await client.PostAsJsonAsync("/api/auth/reset-password",
            new { token, newPassword = "Another-Password-2" });
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);

        var problem = await second.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.InvalidResetToken, problem!.ErrorCode);
    }

    [Fact]
    public async Task An_expired_reset_token_is_rejected()
    {
        var email  = await SeedUserAsync(RoleCode.Candidate);
        var userId = await QuerySingleAsync<int>(
            "SELECT id FROM app_user WHERE email = @email", new { email });

        var token     = "expired-reset-token";
        var tokenHash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

        await ExecuteAsync(
            @"INSERT INTO password_reset_token (app_user_id, token_hash, expires_at)
              VALUES (@userId, @tokenHash, now() - interval '1 minute')",
            new { userId, tokenHash });

        var response = await _fixture.CreateAnonymousClient()
            .PostAsJsonAsync("/api/auth/reset-password", new { token, newPassword = "Reset-Password-1" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------------------------------------------------------------- helpers

    private static string ExtractRefreshCookie(HttpResponseMessage response)
    {
        var header = response.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("__Host-refresh_token=", StringComparison.Ordinal));

        return header.Split(';')[0].Split('=', 2)[1];
    }

    private static Task<HttpResponseMessage> PostWithCookieAsync(
        HttpClient client, string path, string refreshToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Cookie", $"__Host-refresh_token={refreshToken}");
        return client.SendAsync(request);
    }

    private async Task<string> SeedUserAsync(string roleCode, bool mustChange = false)
    {
        var email = $"user-{Guid.NewGuid():N}@example.com";
        var hash  = BCrypt.Net.BCrypt.HashPassword(Password);

        await ExecuteAsync(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id, must_change_password)
              SELECT 'Test User', @email, @hash, r.id, @mustChange FROM role r WHERE r.code = @roleCode",
            new { email, hash, roleCode, mustChange });

        return email;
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

    private sealed record LoginBody(string AccessToken, string Role, bool MustChangePassword);
    private sealed record ProblemBody(int Status, int ErrorCode);
}
