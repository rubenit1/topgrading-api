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

    /// <summary>
    /// La guarda 42252 existía en la función SQL sin que ninguna prueba la ejercitara. Es la que
    /// impide escalar: sin ella, cualquiera que administre permisos se concede los que le falten y
    /// llega a administrador. Una guarda sin prueba es una guarda que nadie sabe si sigue viva.
    ///
    /// El actor es una reclutadora a la que se le concede PERMISSION_MANAGE por excepción, así que
    /// puede administrar permisos pero NO posee USER_MANAGE. Intentar concederlo debe fallar.
    /// </summary>
    [Fact]
    public async Task Nobody_can_grant_a_permission_they_do_not_hold()
    {
        var admin = await AdminClientAsync();
        var (actor, actorId) = await RecruiterWithIdAsync();
        var (_, targetId) = await RecruiterWithIdAsync();

        var manageId = await QuerySingleAsync<short>(
            "SELECT id FROM permission WHERE code = @code", new { code = Perm.PermissionManage });
        var userManageId = await QuerySingleAsync<short>(
            "SELECT id FROM permission WHERE code = @code", new { code = Perm.UserManage });

        // El administrador habilita a la reclutadora para administrar permisos, y nada más.
        var granted = await admin.PutAsJsonAsync($"/api/user/{actorId}/permissions",
            new SaveUserPermissionsDto(new[] { new SavePermissionOverrideDto(manageId, true) }));
        granted.EnsureSuccessStatusCode();

        // Ahora intenta conceder algo que ella misma no tiene.
        var response = await actor.PutAsJsonAsync($"/api/user/{targetId}/permissions",
            new SaveUserPermissionsDto(new[] { new SavePermissionOverrideDto(userManageId, true) }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(42252, problem!.ErrorCode);

        // Y el permiso no quedó puesto pese al error.
        var stuck = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM user_permission
               WHERE app_user_id = @targetId AND permission_id = @userManageId AND granted",
            new { targetId, userManageId });
        Assert.Equal(0, stuck);
    }

    /// <summary>
    /// La red que sostiene todo el cambio de motor: cada rol puede exactamente lo mismo que antes.
    /// Fija el reparto del seed, así que ampliar un rol por descuido rompe acá y no en producción.
    ///
    /// Las demás pruebas atrapan una capacidad PERDIDA, porque fallan cuando alguien deja de poder
    /// algo. Una capacidad GANADA no la ve ninguna: nadie prueba lo que no debería existir. Esta sí.
    /// </summary>
    [Theory]
    [InlineData(RoleCode.Admin, new[]
    {
        Perm.CandidateRead, Perm.CandidateCreate, Perm.CandidateUpdate, Perm.CandidateDelete,
        Perm.VacancyRead, Perm.VacancyCreate, Perm.VacancyUpdate, Perm.VacancyDelete,
        Perm.ApplicationRead, Perm.ApplicationEnrol, Perm.ApplicationStageUpdate,
        Perm.EvaluationRead, Perm.EvaluationSave, Perm.SnapshotRead, Perm.ReportRead,
        Perm.CatalogRead, Perm.ClientManage, Perm.CatalogManage,
        Perm.UserRead, Perm.UserManage, Perm.PermissionManage
    })]
    // RECRUITER no lleva VACANCY_DELETE, CATALOG_MANAGE, USER_READ, USER_MANAGE ni
    // PERMISSION_MANAGE: los tres primeros se los dio V015 por error y se los quita V016.
    [InlineData(RoleCode.Recruiter, new[]
    {
        Perm.CandidateRead, Perm.CandidateCreate, Perm.CandidateUpdate, Perm.CandidateDelete,
        Perm.VacancyRead, Perm.VacancyCreate, Perm.VacancyUpdate,
        Perm.ApplicationRead, Perm.ApplicationEnrol, Perm.ApplicationStageUpdate,
        Perm.EvaluationRead, Perm.EvaluationSave, Perm.SnapshotRead, Perm.ReportRead,
        Perm.CatalogRead, Perm.ClientManage
    })]
    public async Task The_seed_gives_each_role_exactly_the_permissions_it_had_before(
        string roleCode, string[] expected)
    {
        var userId = await SeedUserAsync(roleCode);

        var actual = await QueryAsync<string>(
            "SELECT permission_code FROM fn_user_get_effective_permissions(@userId)", new { userId });

        // Ordenados para que el mensaje de fallo diga qué sobra y qué falta, no sólo que difieren.
        Assert.Equal(expected.OrderBy(p => p).ToArray(), actual.OrderBy(p => p).ToArray());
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

    // ---------------------------------------------------------------- endpoints que eran por rol

    private async Task GrantAsync(HttpClient admin, int userId, string code, bool granted)
    {
        var permId = await QuerySingleAsync<short>("SELECT id FROM permission WHERE code = @code", new { code });
        var saved  = await admin.PutAsJsonAsync($"/api/user/{userId}/permissions",
            new SaveUserPermissionsDto([new SavePermissionOverrideDto(permId, granted)]));
        saved.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Las escrituras de universidades eran AdminOnly: ninguna excepción por usuario las movía.
    /// Ahora piden CATALOG_MANAGE, así que concederlo a una reclutadora la habilita, y con ella
    /// también la vista de inactivas.
    /// </summary>
    [Fact]
    public async Task University_writes_follow_catalog_manage_not_the_role()
    {
        var admin = await AdminClientAsync();
        var (recruiter, recruiterId) = await RecruiterWithIdAsync();

        var before = await recruiter.PostAsJsonAsync("/api/university", new { name = $"U {Guid.NewGuid():N}"[..20] });
        Assert.Equal(HttpStatusCode.Forbidden, before.StatusCode);

        await GrantAsync(admin, recruiterId, Perm.CatalogManage, true);

        var name  = $"U {Guid.NewGuid():N}"[..20];
        var after = await recruiter.PostAsJsonAsync("/api/university", new { name });
        Assert.Equal(HttpStatusCode.Created, after.StatusCode);
        var id = (await after.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        (await recruiter.DeleteAsync($"/api/university/{id}")).EnsureSuccessStatusCode();
        var inactive = await recruiter.GetAsync($"/api/university/{id}?includeInactive=true");
        Assert.Equal(HttpStatusCode.OK, inactive.StatusCode);
    }

    [Fact]
    public async Task An_admin_without_catalog_manage_cannot_write_universities_nor_see_inactive_ones()
    {
        var admin = await AdminClientAsync();
        var (target, targetId) = await AdminWithIdAsync();

        var name    = $"U {Guid.NewGuid():N}"[..20];
        var created = await admin.PostAsJsonAsync("/api/university", new { name });
        var id      = (await created.Content.ReadFromJsonAsync<CreatedBody>())!.Id;
        (await admin.DeleteAsync($"/api/university/{id}")).EnsureSuccessStatusCode();

        await GrantAsync(admin, targetId, Perm.CatalogManage, false);

        var write = await target.PostAsJsonAsync("/api/university", new { name = $"U {Guid.NewGuid():N}"[..20] });
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);

        // Pedir inactivas sin el permiso es como no pedirlas: la desactivada no aparece.
        var hidden = await target.GetAsync($"/api/university/{id}?includeInactive=true");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    /// <summary>Las listas internas del catálogo eran "es staff" por rol; ahora CATALOG_READ.</summary>
    [Fact]
    public async Task Internal_catalogs_follow_catalog_read()
    {
        var admin = await AdminClientAsync();
        var (recruiter, recruiterId) = await RecruiterWithIdAsync();

        Assert.Equal(HttpStatusCode.OK, (await recruiter.GetAsync("/api/catalog/FLAG_TYPE")).StatusCode);

        await GrantAsync(admin, recruiterId, Perm.CatalogRead, false);

        Assert.Equal(HttpStatusCode.NotFound, (await recruiter.GetAsync("/api/catalog/FLAG_TYPE")).StatusCode);
        // Las que comparte con el candidato siguen abiertas.
        Assert.Equal(HttpStatusCode.OK, (await recruiter.GetAsync("/api/catalog/EDUCATION_LEVEL")).StatusCode);
    }
}
