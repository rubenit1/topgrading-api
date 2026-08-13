using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Application;

namespace Topgrading.Api.Repositories;

/// <summary>A candidate's participation in one vacancy.</summary>
public sealed class ApplicationRepo
{
    private const string ApplicationFn =
        "SELECT * FROM fn_crud_application(@option::char(1), @id, @candidateId, @vacancyId, "
      + "@statusCode, @page, @pageSize, @actorId, @recruiterId, @submitted)";

    private readonly string _cs;

    public ApplicationRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    private static object ApplicationArgs(
        string option, int? id = null, int? candidateId = null, int? vacancyId = null,
        string? statusCode = null, int page = 1, int pageSize = 20, int? actorId = null,
        int? recruiterId = null, bool? submitted = null)
        => new { option, id, candidateId, vacancyId, statusCode, page, pageSize, actorId, recruiterId, submitted };

    public async Task<IReadOnlyList<ApplicationDto>> ListApplicationsAsync(
        int? candidateId, int? vacancyId, string? statusCode, int? recruiterId, bool? submitted, int page, int pageSize)
    {
        using var conn = Open();
        return (await conn.QueryAsync<ApplicationDto>(ApplicationFn, ApplicationArgs(
            "R", candidateId: candidateId, vacancyId: vacancyId, statusCode: statusCode,
            recruiterId: recruiterId, submitted: submitted,
            page: page, pageSize: pageSize))).ToList();
    }

    public async Task<ApplicationDto?> GetApplicationAsync(int id)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<ApplicationDto>(
            ApplicationFn, ApplicationArgs("I", id));
    }

    public async Task<ProcMsg> ChangeStatusAsync(int id, string statusCode, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            ApplicationFn, ApplicationArgs("S", id, statusCode: statusCode, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }
}
