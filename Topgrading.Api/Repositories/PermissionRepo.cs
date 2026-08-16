using System.Text.Json;
using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.User;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Repositories;

public sealed class PermissionRepo
{
    private readonly string _cs;

    public PermissionRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    public async Task<HashSet<string>> GetEffectivePermissionsAsync(int userId)
    {
        using var conn = Open();
        var list = await conn.QueryAsync<string>(
            "SELECT * FROM fn_user_get_effective_permissions(@userId)",
            new { userId });

        return new HashSet<string>(list, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<PermissionMatrixItemDto>> GetPermissionsMatrixAsync(int userId)
    {
        using var conn = Open();
        var list = await conn.QueryAsync<PermissionMatrixItemDto>(
            "SELECT * FROM fn_user_get_permissions_matrix(@userId)",
            new { userId });

        return list.AsList();
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task<ProcMsg> SavePermissionsAsync(
        int targetUserId, int actorUserId, IReadOnlyList<SavePermissionOverrideDto> overrides)
    {
        using var conn = Open();
        var json = JsonSerializer.Serialize(overrides, JsonOpts);
        var row = await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_user_save_permissions(@targetUserId, @actorUserId, @json::jsonb)",
            new { targetUserId, actorUserId, json });

        return row ?? new ProcMsg("Unknown error saving permissions", 50000);
    }
}
