namespace Topgrading.Api.Helpers;

/// <summary>
/// Values written to <c>audit_event.action</c>. Constants, not literals: a typo in a string
/// would produce an event nobody ever queries, and tests assert against these names.
/// </summary>
public static class AuditAction
{
    public const string LoginOk                = "LOGIN_OK";
    public const string LoginFailed            = "LOGIN_FAILED";
    public const string Refresh                = "REFRESH";
    public const string RefreshReuseDetected   = "REFRESH_REUSE_DETECTED";
    public const string Logout                 = "LOGOUT";
    public const string PasswordChanged        = "PASSWORD_CHANGED";
    public const string PasswordResetRequested = "PASSWORD_RESET_REQUESTED";
    public const string PasswordResetCompleted = "PASSWORD_RESET_COMPLETED";
    public const string PasswordResetByAdmin   = "PASSWORD_RESET_BY_ADMIN";
    public const string UserCreated            = "USER_CREATED";
    public const string UserUpdated            = "USER_UPDATED";
    public const string UserDeactivated        = "USER_DEACTIVATED";
}

/// <summary>
/// Values written to <c>refresh_token.revoked_reason</c>. These mirror literals inside
/// <c>R__fn_auth.sql</c> and <c>R__fn_crud_app_user.sql</c>; changing one side requires the other.
/// </summary>
public static class RevokeReason
{
    public const string Logout          = "LOGOUT";
    public const string Rotated         = "ROTATED";
    public const string ReuseDetected   = "REUSE_DETECTED";
    public const string PasswordChanged = "PASSWORD_CHANGED";
    public const string PasswordReset   = "PASSWORD_RESET";
    public const string RoleChanged     = "ROLE_CHANGED";
    public const string UserDeactivated = "USER_DEACTIVATED";
}

/// <summary>Entity names used in <c>audit_event.entity_name</c>.</summary>
public static class AuditEntity
{
    public const string AppUser = "app_user";
}
