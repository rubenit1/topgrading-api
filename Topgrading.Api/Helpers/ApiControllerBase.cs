using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Helpers;

/// <summary>
/// Shared translation from the database result tuple to HTTP, so no controller invents its own
/// mapping. Every error leaves as RFC 9457 problem+json carrying the registry code.
/// </summary>
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>The authenticated user id, taken from the token — never from the route or body.</summary>
    protected int CurrentUserId =>
        int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? throw new InvalidOperationException("Authenticated request without a subject claim."));

    protected string? ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString();

    protected string? ClientUserAgent => Request.Headers.UserAgent.ToString();

    protected static bool Succeeded(ProcMsg result) => result.Code is null or < 400;

    protected ObjectResult Problem(int errorCode, string title, string? detail = null)
    {
        var problem = new ProblemDetails
        {
            Status   = ErrorCode.ToHttpStatus(errorCode),
            Title    = title,
            Detail   = detail,
            Instance = Request.Path
        };
        problem.Extensions["errorCode"] = errorCode;

        return StatusCode(problem.Status.Value, problem);
    }

    /// <summary>Maps a failed database result; assumes the caller already checked for success.</summary>
    protected ObjectResult Problem(ProcMsg result) =>
        Problem(result.Code ?? ErrorCode.Internal, "Request failed", result.Message);
}
