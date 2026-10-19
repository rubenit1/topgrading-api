using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Topgrading.Api.Constants;
using Topgrading.Api.DTOs.User;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

/// <summary>
/// <c>GET /api/auth/me</c> es el contrato con el que la web decide qué mostrar. Si lo que dice
/// difiere de lo que la API autoriza, vuelve el descuadre que este endpoint vino a cerrar: por
/// eso se compara siempre contra la misma fuente que usa la autorización.
/// </summary>
public sealed class MeTests : IntegrationTest
{
    public MeTests(ApiFixture fixture) : base(fixture) { }

    private sealed record MeBody(string FullName, string Role, bool MustChangePassword, string[] Permissions);

    private static async Task<MeBody> ReadMeAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MeBody>())!;
    }

    private Task<short> PermissionIdAsync(string code) =>
        QuerySingleAsync<short>("SELECT id FROM permission WHERE code = @code", new { code });

    [Fact]
    public async Task Admin_sees_every_permission_sorted()
    {
        // La columna nace en true (toda cuenta nueva lleva contraseña generada): se apaga para
        // probar que el campo sale de la base y no es una constante.
        var userId = await SeedUserAsync(RoleCode.Admin);
        await ExecuteAsync("UPDATE app_user SET must_change_password = false WHERE id = @userId", new { userId });

        var me = await ReadMeAsync(_fixture.CreateClientFor(RoleCode.Admin, userId));

        Assert.Equal("Staff", me.FullName);
        Assert.Equal(RoleCode.Admin, me.Role);
        Assert.False(me.MustChangePassword);

        var all = await QueryAsync<string>("SELECT code FROM permission WHERE active");
        Assert.Equal(all.Order(StringComparer.Ordinal).ToArray(), me.Permissions);
    }

    [Fact]
    public async Task Recruiter_sees_client_manage_and_not_user_admin()
    {
        var me = await ReadMeAsync(await ClientForAsync(RoleCode.Recruiter));

        Assert.Equal(RoleCode.Recruiter, me.Role);
        // El caso que destapó el descuadre: la API se lo permitía y la web no lo sabía.
        Assert.Contains(Perm.ClientManage, me.Permissions);
        Assert.DoesNotContain(Perm.UserRead, me.Permissions);
        Assert.DoesNotContain(Perm.CatalogManage, me.Permissions);
        Assert.Equal(me.Permissions.Order(StringComparer.Ordinal).ToArray(), me.Permissions);
    }

    [Fact]
    public async Task Me_matches_the_effective_permissions_the_api_enforces()
    {
        var userId = await SeedUserAsync(RoleCode.Recruiter);
        var me     = await ReadMeAsync(_fixture.CreateClientFor(RoleCode.Recruiter, userId));

        var effective = await QueryAsync<string>(
            "SELECT permission_code FROM fn_user_get_effective_permissions(@userId)", new { userId });

        Assert.Equal(effective.Order(StringComparer.Ordinal).ToArray(), me.Permissions);
    }

    /// <summary>
    /// Con la matriz por defecto un candidato no tiene permisos, así que sin la excepción de abajo
    /// esta prueba pasaría aunque /me no filtrara nada. Se le da una concesión por usuario: la
    /// función SQL la cuenta, pero el handler nunca la honra para un CANDIDATE, y /me tampoco.
    /// </summary>
    [Fact]
    public async Task Candidate_gets_its_role_and_no_permissions_even_with_a_grant()
    {
        var adminId     = await SeedUserAsync(RoleCode.Admin);
        var candidateId = await SeedUserAsync(RoleCode.Candidate);
        await ExecuteAsync(
            @"INSERT INTO user_permission (app_user_id, permission_id, granted, assigned_by)
              SELECT @candidateId, id, true, @adminId FROM permission WHERE code = @code",
            new { candidateId, adminId, code = Perm.CandidateRead });

        // Premisa: la fuente de permisos sí lo ve. Si no, la prueba no probaría el filtro.
        Assert.Contains(Perm.CandidateRead, await QueryAsync<string>(
            "SELECT permission_code FROM fn_user_get_effective_permissions(@candidateId)", new { candidateId }));

        var me = await ReadMeAsync(_fixture.CreateClientFor(RoleCode.Candidate, candidateId));

        Assert.Equal(RoleCode.Candidate, me.Role);
        Assert.Empty(me.Permissions);
    }

    [Fact]
    public async Task A_per_user_grant_shows_up_immediately()
    {
        var admin       = await ClientForAsync(RoleCode.Admin);
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);
        var recruiter   = _fixture.CreateClientFor(RoleCode.Recruiter, recruiterId);

        // Primero se lee, para que el cache quede caliente: la prueba es que el PUT lo invalida.
        Assert.DoesNotContain(Perm.UserRead, (await ReadMeAsync(recruiter)).Permissions);

        var saved = await admin.PutAsJsonAsync($"/api/user/{recruiterId}/permissions",
            new SaveUserPermissionsDto([new SavePermissionOverrideDto(await PermissionIdAsync(Perm.UserRead), true)]));
        saved.EnsureSuccessStatusCode();

        Assert.Contains(Perm.UserRead, (await ReadMeAsync(recruiter)).Permissions);
    }

    [Fact]
    public async Task A_per_user_revocation_shows_up_immediately()
    {
        var admin       = await ClientForAsync(RoleCode.Admin);
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);
        var recruiter   = _fixture.CreateClientFor(RoleCode.Recruiter, recruiterId);

        Assert.Contains(Perm.ClientManage, (await ReadMeAsync(recruiter)).Permissions);

        var saved = await admin.PutAsJsonAsync($"/api/user/{recruiterId}/permissions",
            new SaveUserPermissionsDto([new SavePermissionOverrideDto(await PermissionIdAsync(Perm.ClientManage), false)]));
        saved.EnsureSuccessStatusCode();

        var after = await ReadMeAsync(recruiter);
        Assert.DoesNotContain(Perm.ClientManage, after.Permissions);
        Assert.Contains(Perm.CandidateRead, after.Permissions);   // sólo se quitó ese
    }

    [Fact]
    public async Task Without_a_token_it_is_401()
    {
        var response = await _fixture.CreateAnonymousClient().GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_deactivated_account_is_401_even_with_a_valid_token()
    {
        var userId = await SeedUserAsync(RoleCode.Recruiter);
        await ExecuteAsync("UPDATE app_user SET active = false WHERE id = @userId", new { userId });

        var response = await _fixture.CreateClientFor(RoleCode.Recruiter, userId).GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// Durante el cambio obligatorio de contraseña todo lo demás está bloqueado, pero este endpoint
    /// no: es como la web se entera de que tiene que pedir el cambio tras recargar la página.
    /// </summary>
    [Fact]
    public async Task It_answers_while_a_password_change_is_pending()
    {
        var userId = await SeedUserAsync(RoleCode.Recruiter);
        await ExecuteAsync("UPDATE app_user SET must_change_password = true WHERE id = @userId", new { userId });
        var locked = _fixture.CreateClientFor(RoleCode.Recruiter, userId, passwordChangeRequired: true);

        var me = await ReadMeAsync(locked);
        Assert.True(me.MustChangePassword);

        // Y el resto sigue cerrado: abrir /me no abrió nada más.
        Assert.Equal(HttpStatusCode.Forbidden, (await locked.GetAsync("/api/candidate")).StatusCode);
    }

    /// <summary>El contrato es fijo y lo consume otra persona: exactamente estas claves, nada más.</summary>
    [Fact]
    public async Task The_body_carries_exactly_the_contract_fields()
    {
        var response = await (await ClientForAsync(RoleCode.Admin)).GetAsync("/api/auth/me");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var keys = json.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal);
        Assert.Equal(["fullName", "mustChangePassword", "permissions", "role"], keys);
    }
}
