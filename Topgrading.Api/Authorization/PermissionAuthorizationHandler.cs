using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Topgrading.Api.Constants;
using Topgrading.Api.Helpers;
using Topgrading.Api.Services;

namespace Topgrading.Api.Authorization;

public sealed class PermissionRequirement : IAuthorizationRequirement
{
    public string PermissionCode { get; }

    public PermissionRequirement(string permissionCode)
    {
        PermissionCode = permissionCode;
    }
}

public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    private readonly IPermissionCacheService _permissionCache;

    public PermissionAuthorizationHandler(IPermissionCacheService permissionCache)
    {
        _permissionCache = permissionCache;
    }

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var roleClaim = context.User.FindFirst(ClaimTypes.Role)?.Value;
        if (roleClaim == RoleCode.Candidate)
        {
            return;
        }

        var sub = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(sub, out var userId))
        {
            return;
        }

        if (await _permissionCache.HasPermissionAsync(userId, requirement.PermissionCode))
        {
            context.Succeed(requirement);
        }
    }
}
