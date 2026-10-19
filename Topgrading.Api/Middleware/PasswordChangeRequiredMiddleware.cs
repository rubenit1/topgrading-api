using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Middleware;

/// <summary>
/// Enforces the first-login password change at the pipeline level, not in the UI.
/// While the token carries <see cref="AppClaim.PasswordChangeRequired"/>, every endpoint is
/// blocked except the ones needed to change the password or walk away.
///
/// Without this, a system-generated password that travelled by e-mail would stay usable
/// indefinitely by anyone calling the API directly.
///
/// INVARIANT for the auth phase: the claim must be re-stamped from
/// <c>app_user.must_change_password</c> every time an access token is issued — including on
/// refresh — and never copied from the previous token. A token minted without the claim
/// silently removes this lock.
/// </summary>
public sealed class PasswordChangeRequiredMiddleware
{
    /// <summary>
    /// Exact paths, never prefixes: a prefix match would exempt any future sub-route
    /// (<c>/api/auth/logout/all</c>, <c>/health/detailed</c>) without anyone noticing.
    /// </summary>
    private static readonly HashSet<string> AllowedPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/auth/change-password",
        "/api/auth/logout",
        // Sólo lectura del propio perfil: lo mismo que ya devuelven login y refresh en este
        // estado, más los permisos. Sin esto la web no podría saber que debe pedir el cambio.
        "/api/auth/me",
        "/api/auth/refresh",
        "/health"
    };

    private readonly RequestDelegate _next;

    public PasswordChangeRequiredMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, IProblemDetailsService problemDetails)
    {
        var user = context.User;
        var mustChange = user.Identity?.IsAuthenticated == true
                         && string.Equals(user.FindFirst(AppClaim.PasswordChangeRequired)?.Value,
                                          "true", StringComparison.OrdinalIgnoreCase);

        if (mustChange && !IsAllowed(context.Request.Path))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await problemDetails.WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails =
                {
                    Status = StatusCodes.Status403Forbidden,
                    Title  = "Password change required",
                    Detail = "The password must be changed before any other operation.",
                    Extensions = { ["errorCode"] = ErrorCode.PasswordChangeRequired }
                }
            });
            return;
        }

        await _next(context);
    }

    private static bool IsAllowed(PathString path) =>
        path.HasValue && AllowedPaths.Contains(path.Value!.TrimEnd('/'));
}
