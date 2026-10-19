using Dapper;
using Topgrading.Api.Constants;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

/// <summary>
/// <c>R__permission_matrix.sql</c> corre en cada despliegue y deja la base como la declara. Estas
/// pruebas fijan las tres promesas que hace: da lo mismo correrlo una vez que varias, deshace lo
/// que alguien cambie a mano en el reparto por rol, y nunca toca las excepciones por usuario.
///
/// El reparto en sí lo fija <c>The_seed_gives_each_role_exactly_the_permissions_it_had_before</c>.
/// </summary>
public sealed class PermissionMatrixTests : IntegrationTest
{
    private const string Script = "R__permission_matrix.sql";

    public PermissionMatrixTests(ApiFixture fixture) : base(fixture) { }

    /// <summary>Corre el script y devuelve los NOTICE que emitió: lo que queda en el log del pipeline.</summary>
    private async Task<IReadOnlyList<string>> RunScriptAsync()
    {
        var notices = new List<string>();
        using var connection = _fixture.OpenConnection();
        connection.Notice += (_, e) => notices.Add(e.Notice.MessageText);
        await connection.ExecuteAsync(ApiFixture.MigrationScript(Script));
        return notices;
    }

    private sealed record PermissionRow(short Id, string Code, string Name, string? Description,
                                        string Category, short SortOrder, bool Active);

    private sealed record Pair(string RoleCode, string PermissionCode);

    private sealed record Override(int AppUserId, short PermissionId, bool Granted, int AssignedBy,
                                   DateTime AssignedAt);

    private Task<IReadOnlyList<PermissionRow>> PermissionsAsync() => QueryAsync<PermissionRow>(
        @"SELECT id, code, name, description, category, sort_order AS sortorder, active
            FROM permission ORDER BY code");

    private Task<IReadOnlyList<Pair>> RolePairsAsync() => QueryAsync<Pair>(
        @"SELECT r.code AS rolecode, p.code AS permissioncode
            FROM role_permission rp
            JOIN role r       ON r.id = rp.role_id
            JOIN permission p ON p.id = rp.permission_id
           ORDER BY r.code, p.code");

    private Task<IReadOnlyList<Override>> OverridesAsync() => QueryAsync<Override>(
        @"SELECT app_user_id AS appuserid, permission_id AS permissionid, granted,
                   assigned_by AS assignedby, assigned_at AS assignedat
            FROM user_permission ORDER BY app_user_id, permission_id");

    [Fact]
    public async Task Running_it_twice_leaves_exactly_the_same_state()
    {
        await RunScriptAsync();
        var permissions = await PermissionsAsync();
        var pairs       = await RolePairsAsync();

        // Sin nada que corregir, el log del despliegue queda limpio.
        Assert.Empty(await RunScriptAsync());

        // Mismos ids incluidos: un upsert que borrara y reinsertara cambiaría los ids y con
        // ellos las excepciones por usuario que los referencian.
        Assert.Equal(permissions, await PermissionsAsync());
        Assert.Equal(pairs, await RolePairsAsync());
    }

    /// <summary>
    /// Un permiso de más en un rol es una ampliación de privilegio para todos los que lo tengan.
    /// Insertado a mano, debe desaparecer en el siguiente despliegue; y lo editado a mano en el
    /// catálogo vuelve a lo declarado.
    /// </summary>
    [Fact]
    public async Task Hand_made_changes_to_roles_and_catalog_are_undone()
    {
        await RunScriptAsync();
        var permissions = await PermissionsAsync();
        var pairs       = await RolePairsAsync();

        await ExecuteAsync(
            @"INSERT INTO role_permission (role_id, permission_id)
              SELECT r.id, p.id FROM role r, permission p
               WHERE (r.code = 'RECRUITER' AND p.code = 'USER_MANAGE')
                  OR (r.code = 'CANDIDATE' AND p.code = 'CANDIDATE_READ');
              DELETE FROM role_permission rp USING role r, permission p
               WHERE rp.role_id = r.id AND rp.permission_id = p.id
                 AND r.code = 'ADMIN' AND p.code = 'REPORT_READ';
              UPDATE permission SET name = 'Renombrado a mano', sort_order = 99
               WHERE code = 'CANDIDATE_READ';");

        Assert.NotEqual(pairs, await RolePairsAsync());

        await RunScriptAsync();

        Assert.Equal(permissions, await PermissionsAsync());
        Assert.Equal(pairs, await RolePairsAsync());
    }

    /// <summary>
    /// Cada fila que el script agrega, borra o retira queda en el log del pipeline. Sin esto, un
    /// acceso perdido o ganado en un despliegue no lo vería nadie hasta que alguien se quejara.
    /// </summary>
    [Fact]
    public async Task Every_change_it_makes_is_logged_as_a_notice()
    {
        await RunScriptAsync();

        await ExecuteAsync(
            @"INSERT INTO role_permission (role_id, permission_id)
              SELECT r.id, p.id FROM role r, permission p
               WHERE r.code = 'RECRUITER' AND p.code = 'USER_MANAGE';
              DELETE FROM role_permission rp USING role r, permission p
               WHERE rp.role_id = r.id AND rp.permission_id = p.id
                 AND r.code = 'ADMIN' AND p.code = 'REPORT_READ';
              INSERT INTO permission (code, name, category) VALUES ('ZZ_NO_DECLARADO', 'x', 'x');");

        try
        {
            var notices = await RunScriptAsync();

            Assert.Equal(
                [
                    "R__permission_matrix: permiso retirado (active = false): ZZ_NO_DECLARADO",
                    "R__permission_matrix: role_permission agregado: ADMIN -> REPORT_READ",
                    "R__permission_matrix: role_permission borrado: RECRUITER -> USER_MANAGE",
                ],
                notices);
            Assert.False(await QuerySingleAsync<bool>(
                "SELECT active FROM permission WHERE code = 'ZZ_NO_DECLARADO'"));
        }
        finally
        {
            // Nadie lo referencia; se borra para no dejar un permiso inactivo a las demás pruebas.
            await ExecuteAsync("DELETE FROM permission WHERE code = 'ZZ_NO_DECLARADO'");
        }
    }

    [Fact]
    public async Task User_overrides_are_never_touched()
    {
        var adminId     = await SeedUserAsync(RoleCode.Admin);
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);

        // Una concesión y una revocación, las dos formas que puede tener una excepción.
        await ExecuteAsync(
            @"INSERT INTO user_permission (app_user_id, permission_id, granted, assigned_by)
              SELECT @recruiterId, p.id, p.code = 'USER_READ', @adminId
                FROM permission p WHERE p.code IN ('USER_READ', 'CANDIDATE_READ')",
            new { recruiterId, adminId });

        var before = await OverridesAsync();
        Assert.Contains(before, o => o.AppUserId == recruiterId && o.Granted);
        Assert.Contains(before, o => o.AppUserId == recruiterId && !o.Granted);

        await RunScriptAsync();
        await RunScriptAsync();

        Assert.Equal(before, await OverridesAsync());
    }

    /// <summary>
    /// Perm.cs y la tabla, en los dos sentidos. Una constante sin fila es una política que nadie
    /// satisface (le pasó a CLIENT_MANAGE, ver V016); una fila sin constante es un permiso que se
    /// asigna en pantalla y no protege nada.
    /// </summary>
    [Fact]
    public async Task Perm_constants_and_permission_rows_are_the_same_set()
    {
        var constants = PermCatalog.Codes().Order(StringComparer.Ordinal).ToArray();
        var rows      = (await QueryAsync<string>("SELECT code FROM permission WHERE active"))
                        .Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(constants, rows);
        Assert.Empty(await QueryAsync<string>("SELECT code FROM permission WHERE NOT active"));
    }
}

/// <summary>Los códigos declarados en <see cref="Perm"/>, leídos por reflexión.</summary>
internal static class PermCatalog
{
    public static IReadOnlySet<string> Codes() => typeof(Perm)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToHashSet(StringComparer.Ordinal);
}
