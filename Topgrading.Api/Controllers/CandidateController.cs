using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.Constants;
using Topgrading.Api.DTOs.Candidate;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;
using Topgrading.Api.Services;

namespace Topgrading.Api.Controllers;

/// <summary>
/// Candidates as people. The same person can go through several processes over time, so
/// enrolment looks them up by DPI and reuses the account instead of creating a second one.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public sealed class CandidateController : ApiControllerBase
{
    private readonly CandidateRepo _repo;
    private readonly AuthRepo _auth;
    private readonly PasswordService _passwords;
    private readonly IConfiguration _config;
    private readonly ILogger<CandidateController> _logger;
    private readonly CredentialMailer _mailer;
    private readonly IPhotoStorage _storage;
    private readonly IPhotoTokenService _photoTokens;
    private readonly IPermissionCacheService _permissionCache;

    public CandidateController(CandidateRepo repo, AuthRepo auth, PasswordService passwords,
                               IConfiguration config, ILogger<CandidateController> logger,
                               CredentialMailer mailer, IPhotoStorage storage,
                               IPhotoTokenService photoTokens, IPermissionCacheService permissionCache)
    {
        _repo            = repo;
        _auth            = auth;
        _passwords       = passwords;
        _config          = config;
        _logger          = logger;
        _mailer          = mailer;
        _storage         = storage;
        _photoTokens     = photoTokens;
        _permissionCache = permissionCache;
    }

    /// <summary>Search by DPI, e-mail or name — the three things a recruiter has at hand.</summary>
    [HttpGet, Authorize(Policy = Perm.CandidateRead)]
    public async Task<ActionResult<IEnumerable<CandidateListItemDto>>> Search(
        [FromQuery] string? q,
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20)
    {
        // Audited whether or not a term was given: listing the roster without filters is a
        // bigger disclosure than looking up one person, and used to leave no trace at all.
        // The term itself is never stored — it is PII, and the audit table has no business
        // becoming a second copy of it.
        await _auth.WriteAuditAsync(CurrentUserId, AuditAction.CandidateSearched, ip: ClientIp);

        return Ok(await _repo.SearchAsync(q, page, pageSize));
    }

    /// <summary>
    /// The only place the national id is returned. Opening someone's file is the most direct
    /// access to their PII there is, so it leaves a trace of its own.
    /// </summary>
    [HttpGet("{id:int}"), Authorize(Policy = Perm.CandidateRead)]
    public async Task<ActionResult<CandidateDto>> Get(int id)
    {
        if (await _repo.GetAsync(id) is not { } candidate)
            return Problem(ErrorCode.NotFound, "Not found");

        var photoPath = await _repo.GetPhotoPathAsync(id);
        if (!string.IsNullOrEmpty(photoPath))
        {
            var token = _photoTokens.GenerateCandidatePhotoToken(id);
            candidate = candidate with { PhotoUrl = $"/api/candidate/{id}/photo?token={token}" };
        }

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CandidateViewed, AuditEntity.Candidate, id, ClientIp);

        return Ok(candidate);
    }

    /// <summary>
    /// Serves the candidate's portrait photo to authenticated staff or callers with a valid, short-lived signed photo token.
    /// </summary>
    [HttpGet("{id:int}/photo")]
    [AllowAnonymous]
    public async Task<IActionResult> GetPhoto(int id, [FromQuery] string? token = null)
    {
        var isAuthorized = false;
        var actorId = 0;

        if (User.Identity?.IsAuthenticated == true)
        {
            // Sin atajo por rol. Un `IsInRole(Admin) ||` acá le devolvería el acceso a un
            // administrador al que se le negó CANDIDATE_READ con una excepción, mientras la pantalla
            // sigue mostrando "negado aparte". Esa es justamente la casilla que miente. El motor de
            // permisos es la única autoridad; que ADMIN traiga los 20 permisos en el seed ya cubre
            // el caso normal sin necesidad de una excepción en el código.
            if (await _permissionCache.HasPermissionAsync(CurrentUserId, Perm.CandidateRead))
            {
                isAuthorized = true;
                actorId = CurrentUserId;
            }
        }

        if (!isAuthorized && !string.IsNullOrWhiteSpace(token))
        {
            if (_photoTokens.ValidateCandidatePhotoToken(id, token))
            {
                isAuthorized = true;
            }
        }

        if (!isAuthorized)
            return Problem(ErrorCode.InvalidCredentials, "Unauthorized");

        var path = await _repo.GetPhotoPathAsync(id);
        if (path is null)
            return Problem(ErrorCode.NotFound, "Not found");

        var file = await _storage.GetPhotoAsync(path);
        if (file is null)
            return Problem(ErrorCode.NotFound, "Not found");

        if (actorId > 0)
        {
            await _auth.WriteAuditAsync(
                actorId, AuditAction.CandidatePhotoViewed, AuditEntity.Candidate, id, ClientIp);
        }

        return File(file.Value.Stream, file.Value.ContentType);
    }

    /// <summary>
    /// Enrolment deliberately leaves the account alone, so this is where a candidate's name or
    /// e-mail changes: it revokes every live session and records the previous address.
    /// </summary>
    [HttpPut("{id:int}/contact"), Authorize(Policy = Perm.CandidateUpdate)]
    public async Task<IActionResult> UpdateContact(int id, [FromBody] UpdateContactDto dto)
    {
        var row = await _repo.UpdateContactAsync(id, dto.FullName, dto.Email, CurrentUserId);
        var result = new ProcMsg(row.Message, row.Code);
        if (!Succeeded(result)) return Problem(result);

        return Ok(new { message = result.Message, sessionsRevoked = row.EmailChanged });
    }

    /// <summary>
    /// Enrols a candidate in a vacancy, creating the person only if their DPI is new.
    /// A returning candidate keeps the account and the password they already have.
    /// </summary>
    [HttpPost("enrol"), Authorize(Policy = Perm.CandidateCreate)]
    public async Task<IActionResult> Enrol([FromBody] EnrolCandidateDto dto)
    {
        var credential = _passwords.GenerateCredential(GeneratedPasswordLifetime);

        var row = await _repo.EnrolAsync(dto, credential.Hash, credential.ExpiresAt, CurrentUserId);
        var result = new ProcMsg(row.Message, row.Code);
        if (!Succeeded(result)) return Problem(result);

        // La lectura de siempre, con el nombre y el correo guardados: para alguien que ya existía
        // es lo único cierto, porque la inscripción ignora lo que se escribió en el formulario.
        var contact = await _repo.GetAsync(row.CandidateId!.Value);
        var credentialsSent = false;
        if (row.CredentialsNeeded)
        {
            // Credentials also go out to an existing account that never signed in and whose
            // temporary password expired. Enrolment ignores the name and e-mail typed for someone
            // who already exists, so the password must travel to the address on the account:
            // sending it to `dto.Email` would hand a stranger's account to whoever knows the DPI.
            // For a brand-new person both are the same value. There is no fallback to the
            // request on purpose: the function just made the row active, so a miss is a bug, and
            // a bug must not decide where a password goes.
            if (contact is null)
            {
                _logger.LogError("Candidate {CandidateId} vanished before its credentials were mailed", row.CandidateId);
            }
            else
            {
                _logger.LogInformation("Candidate account {CandidateId} credentials issued on enrolment", row.CandidateId);
                // Lo que se informa es si el correo salió, no si se generó la contraseña: decirle
                // a la reclutadora "le llegó" cuando el SMTP falló la deja sin saber que hay que
                // reenviarlo. El fallo ya queda en credential_delivery.
                credentialsSent = await _mailer.SendCandidateAsync(
                    row.AppUserId!.Value, contact.Email, contact.FullName, credential.Plain,
                    "el proceso de selección");
            }

            // Para una persona que ya existía esto es un reinicio de su contraseña, igual que
            // "Reenviar acceso", y queda en la auditoría con el mismo nombre.
            if (!row.PersonCreated)
            {
                await _auth.WriteAuditAsync(
                    CurrentUserId, AuditAction.CredentialsResent, AuditEntity.Candidate,
                    row.CandidateId, ClientIp);
            }
        }

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CandidateEnrolled, AuditEntity.Application,
            row.ApplicationId, ClientIp);

        return Ok(new EnrolResultDto
        {
            CandidateId     = row.CandidateId!.Value,
            ApplicationId     = row.ApplicationId!.Value,
            IsNewPerson       = row.PersonCreated,
            FullName          = contact?.FullName ?? string.Empty,
            CredentialsIssued = row.CredentialsNeeded,
            CredentialsSent   = credentialsSent,
            Message           = row.Message ?? string.Empty
        });
    }

    /// <summary>
    /// Registers a candidate in the global pool without enrolling them in a vacancy immediately.
    /// </summary>
    [HttpPost("create"), Authorize(Policy = Perm.CandidateCreate)]
    public async Task<IActionResult> Create([FromBody] CreateCandidateDto dto)
    {
        var credential = _passwords.GenerateCredential(GeneratedPasswordLifetime);

        var row = await _repo.CreateAsync(dto, credential.Hash, credential.ExpiresAt, CurrentUserId);
        var result = new ProcMsg(row.Message, row.Code);
        if (!Succeeded(result)) return Problem(result);

        if (row.CredentialsNeeded)
        {
            _logger.LogInformation("Candidate account {CandidateId} registered in global pool", row.CandidateId);
            await _mailer.SendCandidateAsync(
                row.AppUserId!.Value, dto.Email, dto.FullName, credential.Plain,
                "el banco de talentos");
        }

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CandidateCreated, AuditEntity.Candidate,
            row.CandidateId, ClientIp);

        return Ok(new CreateCandidateResultDto
        {
            CandidateId     = row.CandidateId!.Value,
            CredentialsSent = row.CredentialsNeeded,
            Message         = row.Message ?? string.Empty
        });
    }

    /// <summary>
    /// Regenerates the password and mails it again. Restricted to candidate accounts by the
    /// SQL function: a recruiter must never be able to reset staff credentials this way.
    /// </summary>
    [HttpPost("{id:int}/resend-credentials"), Authorize(Policy = Perm.CandidateCreate)]
    public async Task<IActionResult> ResendCredentials(int id)
    {
        var credential = _passwords.GenerateCredential(GeneratedPasswordLifetime);

        var result = await _repo.ResendCredentialsAsync(
            id, credential.Hash, credential.ExpiresAt, CurrentUserId);

        if (!Succeeded(result)) return Problem(result);

        var candidate = await _repo.GetAsync(id);
        if (candidate is not null)
        {
            await _mailer.ResendCandidateAsync(
                id, candidate.Email, candidate.FullName, credential.Plain,
                "el proceso de selección");
        }

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CredentialsResent, AuditEntity.Candidate, id, ClientIp);

        return Ok(new { message = result.Message });
    }

    private TimeSpan GeneratedPasswordLifetime =>
        TimeSpan.FromHours(_config.GetValue("GeneratedPassword:ExpiryHours", 72));
}
