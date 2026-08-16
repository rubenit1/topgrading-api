using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.Form;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;
using Topgrading.Api.Services;

namespace Topgrading.Api.Controllers;

/// <summary>
/// The candidate's own professional history. Saved page by page — the form is long and mostly
/// filled from a phone — and frozen the moment it is submitted.
///
/// The candidate is never taken from the route or the body: it is resolved from the token on
/// every call. An application id does appear in the path, because one person can have several
/// processes, and the SQL guard re-checks that it belongs to them.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Policy = AuthPolicy.CandidateOnly)]
public sealed class FormController : ApiControllerBase
{
    private readonly FormRepo _repo;
    private readonly AuthRepo _auth;
    private readonly IPhotoStorage _storage;
    private readonly IPhotoTokenService _photoTokens;
    private readonly IImageProcessor _imageProcessor;

    public FormController(FormRepo repo, AuthRepo auth, IPhotoStorage storage,
                          IPhotoTokenService photoTokens, IImageProcessor imageProcessor)
    {
        _repo           = repo;
        _auth           = auth;
        _storage        = storage;
        _photoTokens    = photoTokens;
        _imageProcessor = imageProcessor;
    }

    [HttpGet("applications")]
    public async Task<IActionResult> MyApplications()
    {
        if (await CandidateIdAsync() is not { } candidateId)
            return Problem(ErrorCode.NotFound, "Not found");

        return Ok(await _repo.MyApplicationsAsync(candidateId));
    }

    [HttpGet("{applicationId:int}")]
    public async Task<IActionResult> Review(int applicationId)
    {
        if (await CandidateIdAsync() is not { } candidateId)
            return Problem(ErrorCode.NotFound, "Not found");

        // Ownership is settled first, with one question. The old shape inferred it from empty
        // result sets, which never happened for an owned application and so proved nothing.
        var (found, _) = await _repo.ReadableAsync(applicationId, candidateId);
        if (!found) return Problem(ErrorCode.NotFound, "Not found");

        var (termsAccepted, termsVersion) = await _repo.TermsStatusAsync(applicationId, candidateId);
        var hasPhoto = await _repo.HasPhotoAsync(candidateId);
        var photoUrl = hasPhoto
            ? $"/api/form/{applicationId}/photo?token={_photoTokens.GenerateFormPhotoToken(applicationId)}"
            : null;

        return Ok(new FormReviewDto
        {
            Education         = await _repo.EducationAsync(applicationId, candidateId),
            Jobs              = await _repo.JobsAsync(applicationId, candidateId),
            SalaryExpectation = await _repo.SalaryExpectationAsync(applicationId, candidateId),
            HasPhoto          = hasPhoto,
            PhotoUrl          = photoUrl,
            ConsentGiven      = await _repo.ConsentGivenAsync(applicationId, candidateId),
            TermsAccepted     = termsAccepted,
            TermsVersion      = termsVersion,
            Blockers          = await _repo.BlockersAsync(applicationId, candidateId)
        });
    }

    [HttpGet("terms/current")]
    public async Task<IActionResult> GetCurrentTerms()
    {
        var terms = await _repo.GetCurrentTermsAsync();
        if (terms is null)
            return Problem(ErrorCode.NotFound, "No active terms found.");

        return Ok(terms);
    }

    // ---------------------------------------------------------------- page saves

    [HttpPut("{applicationId:int}/education")]
    public async Task<IActionResult> SaveEducation(
        int applicationId, [FromBody] SaveEducationDto dto)
        => await WriteAsync(applicationId, (repo, candidateId) =>
               repo.SaveEducationAsync(applicationId, candidateId, dto));

    [HttpDelete("{applicationId:int}/education/{levelId:int}")]
    public async Task<IActionResult> ClearEducation(int applicationId, short levelId)
        => await WriteAsync(applicationId, (repo, candidateId) =>
               repo.ClearEducationAsync(applicationId, candidateId, levelId));

    /// <summary>
    /// Up to five jobs, addressed by their position in the history. Saving the same slot again
    /// overwrites it, so going back and correcting a page is the normal path, not an error.
    /// </summary>
    [HttpPut("{applicationId:int}/jobs/{sortOrder:int}")]
    public async Task<IActionResult> SaveJob(
        int applicationId, short sortOrder, [FromBody] SaveJobDto dto)
    {
        if (sortOrder is < 1 or > 5)
            return Problem(ErrorCode.InvalidPayload, "A history holds at most five jobs.");

        return await WriteAsync(applicationId, (repo, candidateId) =>
            repo.SaveJobAsync(applicationId, candidateId, sortOrder, dto));
    }

    [HttpDelete("{applicationId:int}/jobs/{sortOrder:int}")]
    public async Task<IActionResult> DeleteJob(int applicationId, short sortOrder)
        => await WriteAsync(applicationId, (repo, candidateId) =>
               repo.DeleteJobAsync(applicationId, candidateId, sortOrder));

    [HttpPut("{applicationId:int}/salary-expectation")]
    public async Task<IActionResult> SaveSalaryExpectation(
        int applicationId, [FromBody] SaveSalaryExpectationDto dto)
        => await WriteAsync(applicationId, (repo, candidateId) =>
               repo.SaveSalaryExpectationAsync(applicationId, candidateId, dto.SalaryExpectation));

    [HttpPost("{applicationId:int}/consent")]
    public async Task<IActionResult> AcceptConsent(
        int applicationId, [FromBody] AcceptConsentDto? dto = null)
        => await WriteAsync(applicationId, (repo, candidateId) =>
               repo.AcceptConsentAsync(applicationId, candidateId, dto?.TermsVersionId));

    // ---------------------------------------------------------------- photo

    [HttpGet("{applicationId:int}/photo")]
    [AllowAnonymous]
    public async Task<IActionResult> GetPhoto(int applicationId, [FromQuery] string? token = null)
    {
        int? candidateId = null;

        if (User.Identity?.IsAuthenticated == true)
        {
            candidateId = await CandidateIdAsync();
            if (candidateId is not null)
            {
                var (found, _) = await _repo.ReadableAsync(applicationId, candidateId.Value);
                if (!found)
                    return Problem(ErrorCode.NotFound, "Not found");
            }
            else if (!string.IsNullOrWhiteSpace(token))
            {
                if (!_photoTokens.ValidateFormPhotoToken(applicationId, token))
                    return Problem(ErrorCode.InvalidCredentials, "Unauthorized");
            }
            else
            {
                return Problem(ErrorCode.InvalidCredentials, "Unauthorized");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(token) || !_photoTokens.ValidateFormPhotoToken(applicationId, token))
                return Problem(ErrorCode.InvalidCredentials, "Unauthorized");
        }

        var path = await _repo.GetPhotoPathAsync(applicationId, candidateId);
        if (path is null)
            return Problem(ErrorCode.NotFound, "Not found");

        var file = await _storage.GetPhotoAsync(path);
        if (file is null)
            return Problem(ErrorCode.NotFound, "Not found");

        return File(file.Value.Stream, file.Value.ContentType);
    }

    [HttpPut("{applicationId:int}/photo")]
    [RequestSizeLimit(ImageValidator.MaxSizeBytes)]
    public async Task<IActionResult> UploadPhoto(int applicationId, IFormFile file)
    {
        if (file is null || file.Length == 0)
            return Problem(ErrorCode.InvalidPayload, "No file provided.");

        if (file.Length > ImageValidator.MaxSizeBytes)
            return Problem(ErrorCode.InvalidPayload, "File exceeds maximum allowed size.");

        using var stream = file.OpenReadStream();
        var (isValid, _, _) = ImageValidator.ValidateImage(stream);
        if (!isValid)
            return Problem(ErrorCode.InvalidPayload, "Invalid image format. Only JPEG and PNG are accepted.");

        if (await CandidateIdAsync() is not { } candidateId)
            return Problem(ErrorCode.NotFound, "Not found");

        var (found, writable) = await _repo.ReadableAsync(applicationId, candidateId);
        if (!found) return Problem(ErrorCode.NotFound, "Not found");
        if (!writable) return Problem(ErrorCode.VacancyClosed, "Application is closed or already submitted.");

        stream.Position = 0;
        using var processedStream = await _imageProcessor.ProcessPhotoAsync(stream);
        var relativePath = await _storage.SavePhotoAsync(processedStream, ".jpg");

        var result = await _repo.SavePhotoAsync(applicationId, candidateId, relativePath);
        if (result.Code is { } code)
        {
            await _storage.DeletePhotoAsync(relativePath);
            return Problem(new ProcMsg(result.Message, result.Code));
        }

        if (!string.IsNullOrEmpty(result.OldPhotoPath))
        {
            await _storage.DeletePhotoAsync(result.OldPhotoPath);
        }

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CandidatePhotoUploaded, AuditEntity.Candidate, candidateId, ClientIp);

        var token = _photoTokens.GenerateFormPhotoToken(applicationId);
        return Ok(new
        {
            message = "Photo uploaded successfully.",
            photoUrl = $"/api/form/{applicationId}/photo?token={token}"
        });
    }

    [HttpDelete("{applicationId:int}/photo")]
    public async Task<IActionResult> DeletePhoto(int applicationId)
    {
        if (await CandidateIdAsync() is not { } candidateId)
            return Problem(ErrorCode.NotFound, "Not found");

        var (found, writable) = await _repo.ReadableAsync(applicationId, candidateId);
        if (!found) return Problem(ErrorCode.NotFound, "Not found");
        if (!writable) return Problem(ErrorCode.VacancyClosed, "Application is closed or already submitted.");

        var result = await _repo.DeletePhotoAsync(applicationId, candidateId);
        if (result.Code is { } code)
            return Problem(new ProcMsg(result.Message, result.Code));

        if (!string.IsNullOrEmpty(result.OldPhotoPath))
        {
            await _storage.DeletePhotoAsync(result.OldPhotoPath);
        }

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.CandidatePhotoDeleted, AuditEntity.Candidate, candidateId, ClientIp);

        return Ok(new { message = "Photo deleted." });
    }

    // ---------------------------------------------------------------- submit

    /// <summary>
    /// The one-way door. Runs the checks the page saves deliberately let through, computes the
    /// inconsistency flags from the finished history, and freezes the application.
    /// </summary>
    [HttpPost("{applicationId:int}/submit")]
    public async Task<IActionResult> Submit(int applicationId)
    {
        if (await CandidateIdAsync() is not { } candidateId)
            return Problem(ErrorCode.NotFound, "Not found");

        var jobs    = await _repo.JobsAsync(applicationId, candidateId);
        var periods = jobs.Select(j => new JobPeriod(j.SortOrder, j.StartDate, j.EndDate));
        var flags   = EmploymentFlagCalculator.Calculate(
            periods, DateOnly.FromDateTime(DateTime.UtcNow));

        var result = await _repo.SubmitAsync(applicationId, candidateId, flags);

        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.FormSubmitted, AuditEntity.Application, applicationId, ClientIp);

        return Ok(new { message = result.Message, flags = flags.Count });
    }

    // ---------------------------------------------------------------- helpers

    private Task<int?> CandidateIdAsync() => _repo.CandidateIdForUserAsync(CurrentUserId);

    private async Task<IActionResult> WriteAsync(
        int applicationId, Func<FormRepo, int, Task<ProcMsg>> operation)
    {
        if (await CandidateIdAsync() is not { } candidateId)
            return Problem(ErrorCode.NotFound, "Not found");

        var result = await operation(_repo, candidateId);

        return Succeeded(result) ? Ok(new { message = result.Message }) : Problem(result);
    }
}
