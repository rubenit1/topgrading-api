using System.Text.Json;
using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Form;
using Topgrading.Api.Services;

namespace Topgrading.Api.Repositories;

/// <summary>
/// The candidate's own form. Every method takes the candidate id resolved from the token —
/// there is no overload that accepts one from the request.
/// </summary>
public sealed class FormRepo
{
    private readonly string _cs;

    public FormRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    /// <summary>Resolves the candidate behind an authenticated account; null if that account is not one.</summary>
    public async Task<int?> CandidateIdForUserAsync(int appUserId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<int?>(
            @"SELECT c.id FROM candidate c JOIN app_user u ON u.id = c.app_user_id
               WHERE c.app_user_id = @appUserId AND c.active AND u.active",
            new { appUserId });
    }

    public async Task<IReadOnlyList<MyApplicationDto>> MyApplicationsAsync(int candidateId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<MyApplicationDto>(
            "SELECT * FROM fn_form_my_applications(@candidateId)", new { candidateId })).ToList();
    }

    /// <summary>One round trip to answer "is this theirs, and can they still write to it?".</summary>
    public async Task<(bool Found, bool Writable)> ReadableAsync(int applicationId, int candidateId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<ReadableRow>(
            "SELECT * FROM fn_form_readable_application(@applicationId, @candidateId)",
            new { applicationId, candidateId });

        return (row is not null, row?.Writable ?? false);
    }

    /// <summary>
    /// Read from the same function the submit enforces, so the review screen can never tell the
    /// candidate they may send when the submit would refuse.
    /// </summary>
    public async Task<IReadOnlyList<string>> BlockersAsync(int applicationId, int candidateId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<string>(
            "SELECT blocker FROM fn_form_blockers(@applicationId, @candidateId)",
            new { applicationId, candidateId })).ToList();
    }

    public async Task<IReadOnlyList<FormEducationDto>> EducationAsync(int applicationId, int candidateId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<FormEducationDto>(
            "SELECT * FROM fn_form_education_list(@applicationId, @candidateId)",
            new { applicationId, candidateId })).ToList();
    }

    public async Task<IReadOnlyList<FormJobDto>> JobsAsync(int applicationId, int candidateId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<FormJobDto>(
            "SELECT * FROM fn_form_job_list(@applicationId, @candidateId)",
            new { applicationId, candidateId })).ToList();
    }

    public async Task<ProcMsg> SaveEducationAsync(
        int applicationId, int candidateId, SaveEducationDto dto)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            @"SELECT * FROM fn_form_save_education(@applicationId, @candidateId, @educationLevelId,
                                                   @universityId, @institution, @programName,
                                                   @educationStatusId, @termRegime::char(1), @termNumber)",
            new
            {
                applicationId,
                candidateId,
                educationLevelId  = dto.EducationLevelId,
                universityId      = dto.UniversityId,
                institution       = dto.Institution,
                programName       = dto.ProgramName,
                educationStatusId = dto.EducationStatusId,
                termRegime        = dto.TermRegime,
                termNumber        = dto.TermNumber
            }))!;
    }

    public async Task<ProcMsg> ClearEducationAsync(int applicationId, int candidateId, short levelId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_form_clear_education(@applicationId, @candidateId, @levelId)",
            new { applicationId, candidateId, levelId }))!;
    }

    public async Task<ProcMsg> SaveJobAsync(
        int applicationId, int candidateId, short sortOrder, SaveJobDto dto)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            @"SELECT * FROM fn_form_save_job(@applicationId, @candidateId, @sortOrder, @companyName,
                                             @positionName, @startDate, @endDate, @monthlySalary,
                                             @leavingReasonCode::char(1), @supervisorRatingCode::char(1),
                                             @supervisorName, @supervisorTitle, @supervisorPhone,
                                             @supervisorEmail)",
            new
            {
                applicationId, candidateId, sortOrder,
                companyName          = dto.CompanyName,
                positionName         = dto.PositionName,
                startDate            = dto.StartDate,
                endDate              = dto.EndDate,
                monthlySalary        = dto.MonthlySalary,
                leavingReasonCode    = dto.LeavingReasonCode,
                supervisorRatingCode = dto.SupervisorRatingCode,
                supervisorName       = dto.SupervisorName,
                supervisorTitle      = dto.SupervisorTitle,
                supervisorPhone      = dto.SupervisorPhone,
                supervisorEmail      = dto.SupervisorEmail
            }))!;
    }

    public async Task<ProcMsg> DeleteJobAsync(int applicationId, int candidateId, short sortOrder)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_form_delete_job(@applicationId, @candidateId, @sortOrder)",
            new { applicationId, candidateId, sortOrder }))!;
    }

    public async Task<ProcMsg> SaveSalaryExpectationAsync(
        int applicationId, int candidateId, decimal? salaryExpectation)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_form_save_salary_expectation(@applicationId, @candidateId, @salaryExpectation)",
            new { applicationId, candidateId, salaryExpectation }))!;
    }

    public async Task<decimal?> SalaryExpectationAsync(int applicationId, int candidateId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<decimal?>(
            @"SELECT salary_expectation FROM application
               WHERE id = @applicationId AND candidate_id = @candidateId AND active",
            new { applicationId, candidateId });
    }

    public async Task<TermsVersionDto?> GetCurrentTermsAsync()
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<TermsVersionDto>(
            "SELECT * FROM fn_form_get_current_terms()");
    }

    public async Task<ProcMsg> AcceptConsentAsync(
        int applicationId, int candidateId, short? termsVersionId = null)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_form_accept_consent(@applicationId, @candidateId, @termsVersionId)",
            new { applicationId, candidateId, termsVersionId }))!;
    }

    public async Task<bool> ConsentGivenAsync(int applicationId, int candidateId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<bool>(
            @"SELECT consent_accepted_at IS NOT NULL FROM application
               WHERE id = @applicationId AND candidate_id = @candidateId AND active",
            new { applicationId, candidateId });
    }

    public async Task<(bool TermsAccepted, string? TermsVersion)> TermsStatusAsync(int applicationId, int candidateId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<TermsStatusRow>(
            @"SELECT (a.terms_version_id IS NOT NULL AND a.terms_accepted_at IS NOT NULL) AS Accepted,
                     t.version AS Version
                FROM application a
                LEFT JOIN terms_version t ON t.id = a.terms_version_id
               WHERE a.id = @applicationId AND a.candidate_id = @candidateId AND a.active",
            new { applicationId, candidateId });

        return (row?.Accepted ?? false, row?.Version);
    }

    private sealed record TermsStatusRow(bool Accepted, string? Version);

    public async Task<SavePhotoResultRow> SavePhotoAsync(int applicationId, int candidateId, string photoPath)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<SavePhotoResultRow>(
            "SELECT * FROM fn_form_save_photo(@applicationId, @candidateId, @photoPath)",
            new { applicationId, candidateId, photoPath }))!;
    }

    public async Task<SavePhotoResultRow> DeletePhotoAsync(int applicationId, int candidateId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<SavePhotoResultRow>(
            "SELECT * FROM fn_form_delete_photo(@applicationId, @candidateId)",
            new { applicationId, candidateId }))!;
    }

    public async Task<string?> GetPhotoPathAsync(int applicationId, int? candidateId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<string?>(
            "SELECT photo_path FROM fn_form_get_photo(@applicationId, @candidateId)",
            new { applicationId, candidateId });
    }

    public async Task<bool> HasPhotoAsync(int candidateId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<bool>(
            @"SELECT photo_path IS NOT NULL AND photo_path <> '' FROM candidate
               WHERE id = @candidateId AND active",
            new { candidateId });
    }

    private sealed record ReadableRow(int ApplicationId, bool Writable);

    /// <summary>
    /// The flags are computed in the API from the submitted jobs and handed over, so the record
    /// keeps the analysis as of the moment it was sent rather than one that drifts with today.
    /// </summary>
    public async Task<ProcMsg> SubmitAsync(
        int applicationId, int candidateId, IReadOnlyList<(string Code, string Detail)> flags)
    {
        var payload = JsonSerializer.Serialize(flags.Select(f => new { code = f.Code, detail = f.Detail }));

        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_form_submit(@applicationId, @candidateId, @payload::jsonb)",
            new { applicationId, candidateId, payload }))!;
    }
}

public sealed record SavePhotoResultRow(string? Message, int? Code, string? OldPhotoPath);
