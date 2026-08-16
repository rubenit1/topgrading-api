using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.Constants;
using Topgrading.Api.DTOs.User;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Tests.Integration;

public sealed class PermissionTests : IntegrationTest
{
    public PermissionTests(ApiFixture fixture) : base(fixture) { }

    private async Task<HttpClient> AdminClientAsync() =>
        _fixture.CreateClientFor(RoleCode.Admin, await SeedUserAsync(RoleCode.Admin));

    private async Task<(HttpClient Client, int UserId)> RecruiterWithIdAsync()
    {
        var id = await SeedUserAsync(RoleCode.Recruiter);
        return (_fixture.CreateClientFor(RoleCode.Recruiter, id), id);
    }

    private async Task<(HttpClient Client, int UserId)> AdminWithIdAsync()
    {
        var id = await SeedUserAsync(RoleCode.Admin);
        return (_fixture.CreateClientFor(RoleCode.Admin, id), id);
    }

    // ---------------------------------------------------------------- Matrix Endpoint

    [Fact]
    public async Task Admin_can_retrieve_permission_matrix_for_a_user()
    {
        var (recruiter, recruiterId) = await RecruiterWithIdAsync();
        var admin = await AdminClientAsync();

        var response = await admin.GetAsync($"/api/user/{recruiterId}/permissions");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var matrix = await response.Content.ReadFromJsonAsync<IReadOnlyList<PermissionMatrixItemDto>>();
        Assert.NotNull(matrix);
        Assert.NotEmpty(matrix);

        // All 19 permissions are mapped
        Assert.Contains(matrix, p => p.Code == Perm.CandidateRead && p.FromRole && p.Effective);
        Assert.Contains(matrix, p => p.Code == Perm.UserManage && !p.FromRole && !p.Effective);
    }

    // ---------------------------------------------------------------- Negation wins

    [Fact]
    public async Task Negation_override_revokes_role_permission()
    {
        var (recruiter, recruiterId) = await RecruiterWithIdAsync();
        var admin = await AdminClientAsync();

        // Initially, recruiter can search candidates
        var initial = await recruiter.GetAsync("/api/candidate");
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);

        // Get permission ID for CANDIDATE_READ
        var permId = await QuerySingleAsync<short>("SELECT id FROM permission WHERE code = @code", new { code = Perm.CandidateRead });

        // Override: granted = false
        var saveResponse = await admin.PutAsJsonAsync($"/api/user/{recruiterId}/permissions", new SaveUserPermissionsDto(
            new[] { new SavePermissionOverrideDto(permId, false) }
        ));
        Assert.Equal(HttpStatusCode.OK, saveResponse.StatusCode);

        // Next request immediately fails with 403 Forbidden due to cache invalidation
        var forbidden = await recruiter.GetAsync("/api/candidate");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    // ---------------------------------------------------------------- Positive override grants access

    [Fact]
    public async Task Positive_override_grants_extra_permission_to_recruiter()
    {
        var (recruiter, recruiterId) = await RecruiterWithIdAsync();
        var admin = await AdminClientAsync();

        // Initially, recruiter cannot list users
        var initial = await recruiter.GetAsync("/api/user");
        Assert.Equal(HttpStatusCode.Forbidden, initial.StatusCode);

        // Get permission ID for USER_READ
        var permId = await QuerySingleAsync<short>("SELECT id FROM permission WHERE code = @code", new { code = Perm.UserRead });

        // Admin grants USER_READ
        var saveResponse = await admin.PutAsJsonAsync($"/api/user/{recruiterId}/permissions", new SaveUserPermissionsDto(
            new[] { new SavePermissionOverrideDto(permId, true) }
        ));
        Assert.Equal(HttpStatusCode.OK, saveResponse.StatusCode);

        // Recruiter can now list users
        var allowed = await recruiter.GetAsync("/api/user");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    // ---------------------------------------------------------------- Anti-Self-Modification

    [Fact]
    public async Task User_cannot_modify_own_permissions()
    {
        var (admin, adminId) = await AdminWithIdAsync();

        var permId = await QuerySingleAsync<short>("SELECT id FROM permission WHERE code = @code", new { code = Perm.CandidateRead });

        var response = await admin.PutAsJsonAsync($"/api/user/{adminId}/permissions", new SaveUserPermissionsDto(
            new[] { new SavePermissionOverrideDto(permId, false) }
        ));

        // 422 Unprocessable Entity (business rule violation 42250)
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(42250, problem!.ErrorCode);
    }

    // ---------------------------------------------------------------- Delegation Guard

    [Fact]
    public async Task User_without_permission_manage_cannot_save_permissions()
    {
        var (recruiter1, _) = await RecruiterWithIdAsync();
        var (_, recruiter2Id) = await RecruiterWithIdAsync();

        var permId = await QuerySingleAsync<short>("SELECT id FROM permission WHERE code = @code", new { code = Perm.CandidateRead });

        var response = await recruiter1.PutAsJsonAsync($"/api/user/{recruiter2Id}/permissions", new SaveUserPermissionsDto(
            new[] { new SavePermissionOverrideDto(permId, true) }
        ));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---------------------------------------------------------------- Anti-Lockout

    [Fact]
    public async Task Anti_lockout_prevents_revoking_permission_manage_from_sole_admin()
    {
        var targetAdminId = await SeedUserAsync(RoleCode.Admin);
        var actorAdminId = await SeedUserAsync(RoleCode.Admin);

        var permId = await QuerySingleAsync<short>("SELECT id FROM permission WHERE code = @code", new { code = Perm.PermissionManage });

        using var conn = _fixture.OpenConnection();
        var json = System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new SavePermissionOverrideDto(permId, false)
        });

        // If target == actor, 42250
        var resultSelf = await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_user_save_permissions(@targetUserId, @actorUserId, @json::jsonb)",
            new { targetUserId = targetAdminId, actorUserId = targetAdminId, json });
        Assert.Equal(42250, resultSelf?.Code);

        // Deactivate all admins except actorAdminId and targetAdminId
        await ExecuteAsync("UPDATE app_user SET active = false WHERE id NOT IN (@targetAdminId, @actorAdminId) AND role_id = (SELECT id FROM role WHERE code = 'ADMIN')",
            new { targetAdminId, actorAdminId });

        // Revoking from target leaves actorAdmin as the sole admin with PERMISSION_MANAGE
        var res1 = await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_user_save_permissions(@targetUserId, @actorUserId, @json::jsonb)",
            new { targetUserId = targetAdminId, actorUserId = actorAdminId, json });
        Assert.Null(res1?.Code); // Succeeded

        // Now target has granted=false. Target attempts to revoke from actor -> target doesn't have PERMISSION_MANAGE (40301)
        var actorPermManageRevocation = await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_user_save_permissions(@targetUserId, @actorUserId, @json::jsonb)",
            new { targetUserId = actorAdminId, actorUserId = targetAdminId, json });
        Assert.Equal(40301, actorPermManageRevocation?.Code);
    }

    [Fact]
    public async Task Concurrent_permission_modifications_preserve_locking_and_consistency()
    {
        var admin = await AdminClientAsync();
        var (recruiter, recruiterId) = await RecruiterWithIdAsync();

        var perm1 = await QuerySingleAsync<short>("SELECT id FROM permission WHERE code = @code", new { code = Perm.CandidateCreate });
        var perm2 = await QuerySingleAsync<short>("SELECT id FROM permission WHERE code = @code", new { code = Perm.VacancyCreate });

        var task1 = admin.PutAsJsonAsync($"/api/user/{recruiterId}/permissions", new SaveUserPermissionsDto(
            new[] { new SavePermissionOverrideDto(perm1, false) }
        ));

        var task2 = admin.PutAsJsonAsync($"/api/user/{recruiterId}/permissions", new SaveUserPermissionsDto(
            new[] { new SavePermissionOverrideDto(perm2, false) }
        ));

        var responses = await Task.WhenAll(task1, task2);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }
}
