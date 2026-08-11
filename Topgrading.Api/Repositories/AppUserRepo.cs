using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.User;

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
        var row = await conn.QueryFirstOrDefaultAsync<CrudRow>(
            Fn, Args("C", null, fullName, email, passwordHash, roleCode, mustChange, passwordExpiresAt, actorId));

        return (new ProcMsg(row?.Message, row?.Code), row?.Id);
    }

    public async Task<IEnumerable<UserDto>> ListAsync(string? roleCode = null)
    {
        using var conn = Open();
        return await conn.QueryAsync<UserDto>(Fn, Args("R", roleCode: roleCode));
    }

    public async Task<UserDto?> GetAsync(int id)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<UserDto>(Fn, Args("I", id));
    }

    public async Task<ProcMsg> UpdateAsync(int id, string fullName, string email, string? roleCode, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<CrudRow>(
            Fn, Args("U", id, fullName, email, roleCode: roleCode, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> DeactivateAsync(int id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<CrudRow>(Fn, Args("D", id, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    /// <summary>
    /// The function returns one shape for every option; mutations leave the read columns null.
    /// Init-only properties, not a positional record: Dapper matches a positional record by full
    /// constructor signature, which cannot work against a wider result set.
    /// </summary>
    private sealed record CrudRow
    {
        public string? Message { get; init; }
        public int?    Code    { get; init; }
        public int?    Id      { get; init; }
    }
}
