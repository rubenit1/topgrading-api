namespace Topgrading.Api.DTOs.User;

public sealed record PermissionMatrixItemDto(
    short PermissionId,
    string Code,
    string Name,
    string? Description,
    string Category,
    short SortOrder,
    bool FromRole,
    bool? GrantedOverride,
    bool Effective);

public sealed record SavePermissionOverrideDto(
    short PermissionId,
    bool? Granted);

public sealed record SaveUserPermissionsDto(
    IReadOnlyList<SavePermissionOverrideDto> Overrides);
