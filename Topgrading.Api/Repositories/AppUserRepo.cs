using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.User;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Repositories;

public sealed class AppUserRepo
{
    // The option travels as text with an explicit cast, so the call never depends on how the
    // driver happens to map a CLR char.
    private const string Fn = "SELECT * FROM fn_crud_app_user(@option::char(1), @id, @fullName, @email, "
                            + "@passwordHash, @roleCode, @mustChange, @passwordExpiresAt, @actorId)";

    private readonly string _cs;

    public AppUserRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    private static object Args(
        string option, int? id = null, string? fullName = null, string? email = null,
        string? passwordHash = null, string? roleCode = null, bool? mustChange = null,
        DateTime? passwordExpiresAt = null, int? actorId = null)
        => new { option, id, fullName, email, passwordHash, roleCode, mustChange, passwordExpiresAt, actorId };

    public async Task<(ProcMsg Result, int? Id)> CreateAsync(
        string fullName, string email, string passwordHash, string roleCode,
        bool mustChange, DateTime? passwordExpiresAt, int? actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            Fn, Args("C", null, fullName, email, passwordHash, roleCode, mustChange, passwordExpiresAt, actorId));

        return (new ProcMsg(row?.Message, row?.Code), row?.Id);
    }

    public async Task<IEnumerable<UserDto>> ListAsync(string? roleCode = null)
    {
        using var conn = Open();
        return await conn.QueryAsync<UserDto>(Fn, Args("R", roleCode: roleCode));
    }

    /// <summary>
    /// Las reclutadoras activas, para el selector de "quién lleva esta vacante". Proyecta sólo
    /// id y nombre porque la lista la puede leer cualquier miembro del staff, no sólo Admin.
    /// </summary>
    public async Task<IEnumerable<StaffOptionDto>> ListRecruiterOptionsAsync()
    {
        using var conn = Open();
        var users = await conn.QueryAsync<UserDto>(Fn, Args("R", roleCode: RoleCode.Recruiter));

        return users
            .Where(user => user.Active)
            .Select(user => new StaffOptionDto { Id = user.Id, FullName = user.FullName })
            .OrderBy(user => user.FullName);
    }

    public async Task<UserDto?> GetAsync(int id)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<UserDto>(Fn, Args("I", id));
    }

    public async Task<ProcMsg> UpdateAsync(int id, string fullName, string email, string? roleCode, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            Fn, Args("U", id, fullName, email, roleCode: roleCode, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> DeactivateAsync(int id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(Fn, Args("D", id, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }
}
