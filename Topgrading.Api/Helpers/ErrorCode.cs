namespace Topgrading.Api.Helpers;

/// <summary>
/// Central error-code registry. Format: 5 digits = HTTP status (3) + specific (2).
/// SQL functions return these in their <c>code</c> column; the API surfaces them as the
/// <c>errorCode</c> extension member of an RFC 9457 problem+json response.
///
/// RULE: a code that is not declared here does not exist. Adding a code to a SQL function
/// without registering it here is a review finding.
/// </summary>
public static class ErrorCode
{
    // 400 — malformed or invalid input
    public const int InvalidPayload    = 40001; // required field missing / malformed
    public const int InvalidDates      = 40002; // end before start, future dates
    public const int InvalidResetToken = 40003; // password reset token unknown, expired or already used
    public const int WeakPassword      = 40004; // new password fails the policy

    // 401 — authentication failed. Login always answers the generic one, never a specific reason.
    public const int InvalidCredentials  = 40101; // wrong password, unknown user, inactive, locked, expired password
    public const int InvalidRefreshToken = 40102; // unknown, expired, revoked or already rotated

    // 403 — authenticated but not allowed
    public const int PasswordChangeRequired = 40301; // must change password before doing anything else
    public const int TargetNotCandidate     = 40302; // credential resend aimed at a non-candidate account

    // 404 — absent OR not visible to the caller (never distinguish the two)
    public const int NotFound = 40401;

    // 409 — conflict with current state
    // Unique violation where naming the field would tell the user nothing they did not just type:
    // client name/NIT, university name, competency number, candidate already enrolled here.
    public const int Duplicate       = 40901;
    public const int ApplicationFrozen = 40902; // submitted_at is set: no more writes
    public const int NotSubmittedYet   = 40903; // nothing to evaluate: the candidate has not sent the form
    public const int DecisionClosed    = 40904; // the decision is final; the evaluation is read-only

    // Split out of Duplicate: registering a candidate takes a DPI and an e-mail, and while both
    // collisions answered 40901 the screen could only say "the DPI or the e-mail already exists",
    // leaving the recruiter to guess which of the two fields to correct.
    public const int DuplicateNationalId = 40905; // that DPI already belongs to a registered person
    public const int DuplicateEmail      = 40906; // that e-mail already belongs to another account

    // 422 — well-formed but violates a business rule
    public const int BusinessRule = 42201; // 4th culture question, score out of 1..5, etc.

    // Split out of BusinessRule: while both cases shared 42201 no client could tell them apart,
    // and the vacancy screen ended up telling a recruiter to reopen a vacancy that was open
    // because the real cause was a deactivated account.
    public const int VacancyClosed            = 42202; // the process is closed: no writes against it
    public const int TargetAccountDeactivated = 42203; // that person's account is no longer active

    // Split out of BusinessRule: the wizard has to put this one next to the dates of the job that
    // collides and name the other job, which it cannot do from a code shared with a missing
    // supervisor phone.
    public const int JobDatesOverlap = 42204; // the job's dates overlap another job in the history

    // 429 — rate limiting
    public const int ResendRateLimited = 42901; // too many credential resends in window

    // 500
    public const int Internal = 50001;

    /// <summary>Maps a registry code to its HTTP status (its first three digits).</summary>
    public static int ToHttpStatus(int code) =>
        code is >= 10000 and <= 99999 ? code / 100 : StatusCodes.Status500InternalServerError;
}
