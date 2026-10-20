using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Candidate;

namespace Topgrading.Api.Repositories;

public sealed record ContactUpdateRow(string? Message, int? Code, bool EmailChanged);

public sealed record EnrolRow(
    string? Message, int? Code, int? CandidateId, int? ApplicationId,
    int? AppUserId, bool CredentialsNeeded, bool PersonCreated);

/// <summary>
/// What `fn_candidate_create` returns. Has its own type because pool registration does not
/// create an application, so there is no application_id.
/// </summary>
public sealed record CreateCandidateRow(
    string? Message, int? Code, int? CandidateId, int? AppUserId, bool CredentialsNeeded);

/// <summary>The person, and their participation in each vacancy.</summary>
public sealed class CandidateRepo
{
    private const string CandidateFn =
        "SELECT * FROM fn_crud_candidate(@option::char(1), @id, @search, @page, @pageSize)";

    private const string ApplicationFn =
        "SELECT * FROM fn_crud_application(@option::char(1), @id, @candidateId, @vacancyId, "
      + "@statusCode, @page, @pageSize, @actorId)";

    private readonly string _cs;

    public CandidateRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    // ---------------------------------------------------------------- candidates

    /// <summary>
    /// La función devuelve en <c>national_id</c> sólo los últimos cuatro dígitos para la opción R.
    /// Se proyecta a un DTO cuyo nombre lo dice, para que nadie lo pinte como el documento entero.
    /// </summary>
    public async Task<IReadOnlyList<CandidateListItemDto>> SearchAsync(string? search, int page, int pageSize)
    {
        using var conn = Open();
        var rows = await conn.QueryAsync<CandidateDto>(
            CandidateFn, new { option = "R", id = (int?)null, search, page, pageSize });

        return rows.Select(row => new CandidateListItemDto
        {
            Id               = row.Id,
            NationalIdLast4  = row.NationalId,
            FullName         = row.FullName,
            Email            = row.Email,
            ApplicationCount = row.ApplicationCount,
            OpenCount        = row.OpenCount,
            LastActivityAt   = row.LastActivityAt,
            Active           = row.Active,
        }).ToList();
    }

    public async Task<CandidateDto?> GetAsync(int id)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<CandidateDto>(
            CandidateFn, new { option = "I", id, search = (string?)null, page = 1, pageSize = 20 });
    }

    /// <summary>
    /// Finds or creates the person and enrols them in one call.
    /// <c>CredentialsNeeded</c> is true when the account was just created, or when it never got
    /// past its first sign-in and the temporary password expired (it gets a fresh one).
    /// </summary>
    public async Task<EnrolRow> EnrolAsync(
        EnrolCandidateDto dto, string passwordHash, DateTime expiresAt, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<EnrolRow>(
            @"SELECT * FROM fn_candidate_enrol(@nationalId, @fullName, @email, @vacancyId,
                                               @passwordHash, @expiresAt, @actorId)",
            new
            {
                nationalId = dto.NationalId, fullName = dto.FullName, email = dto.Email,
                vacancyId  = dto.VacancyId, passwordHash, expiresAt, actorId
            }))!;
    }

    public async Task<CreateCandidateRow> CreateAsync(
        CreateCandidateDto dto, string passwordHash, DateTime expiresAt, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<CreateCandidateRow>(
            @"SELECT * FROM fn_candidate_create(@nationalId, @fullName, @email,
                                                @passwordHash, @expiresAt, @actorId)",
            new
            {
                nationalId = dto.NationalId, fullName = dto.FullName, email = dto.Email,
                passwordHash, expiresAt, actorId
            }))!;
    }

    /// <summary>
    /// Keyed by candidate id, not by account id: the two come from independent sequences, so a
    /// generic "user id" parameter here would let one be passed where the other is expected and
    /// quietly reset a different person's password.
    /// </summary>
    public async Task<ProcMsg> ResendCredentialsAsync(
        int candidateId, string passwordHash, DateTime expiresAt, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            @"SELECT * FROM fn_candidate_resend_credentials(@candidateId, @passwordHash,
                                                            @expiresAt, @actorId)",
            new { candidateId, passwordHash, expiresAt, actorId }))!;
    }

    /// <summary>
    /// Its own operation, not part of enrolment: enrolment used to rewrite the account's
    /// e-mail, which let anyone holding the DPI redirect a stranger's account and take it over
    /// through the reset flow.
    /// </summary>
    public async Task<ContactUpdateRow> UpdateContactAsync(
        int candidateId, string fullName, string email, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ContactUpdateRow>(
            "SELECT * FROM fn_candidate_update_contact(@candidateId, @fullName, @email, @actorId)",
            new { candidateId, fullName, email, actorId }))!;
    }

    public async Task<string?> GetPhotoPathAsync(int candidateId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<string?>(
            "SELECT photo_path FROM fn_candidate_get_photo(@candidateId)",
            new { candidateId });
    }
}
