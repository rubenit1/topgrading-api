using Microsoft.Extensions.Caching.Memory;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Services;

public interface IPermissionCacheService
{
    Task<bool> HasPermissionAsync(int userId, string permissionCode);
    Task<HashSet<string>> GetEffectivePermissionsAsync(int userId);
    void InvalidateUserPermissions(int userId);
}

public sealed class PermissionCacheService : IPermissionCacheService
{
    private readonly PermissionRepo _repo;
    private readonly IMemoryCache _cache;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    public PermissionCacheService(PermissionRepo repo, IMemoryCache cache)
    {
        _repo  = repo;
        _cache = cache;
    }

    private static string CacheKey(int userId) => $"perm:{userId}";

    public async Task<HashSet<string>> GetEffectivePermissionsAsync(int userId)
    {
        return await _cache.GetOrCreateAsync(CacheKey(userId), entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            return _repo.GetEffectivePermissionsAsync(userId);
        }) ?? [];
    }

    public async Task<bool> HasPermissionAsync(int userId, string permissionCode)
    {
        var perms = await GetEffectivePermissionsAsync(userId);
        return perms.Contains(permissionCode);
    }

    public void InvalidateUserPermissions(int userId)
    {
        _cache.Remove(CacheKey(userId));
    }
}
