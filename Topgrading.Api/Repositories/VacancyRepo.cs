using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Vacancy;

namespace Topgrading.Api.Repositories;

/// <summary>Vacancies and what each one evaluates.</summary>
public sealed class VacancyRepo
{
    private const string VacancyFn =
        "SELECT * FROM fn_crud_vacancy(@option::char(1), @id, @clientId, @positionName, "
      + "@positionTemplateId, @recruiterId, @open, @page, @pageSize, @actorId, "
      + "@salaryMin, @salaryMax, @closeReasonId, @finalSalary, @competencyIds::smallint[])";

    private readonly string _cs;

    public VacancyRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    // ---------------------------------------------------------------- vacancies

    private static object VacancyArgs(
        string option, int? id = null, int? clientId = null, string? positionName = null,
        short? positionTemplateId = null, int? recruiterId = null, bool? open = null,
        int page = 1, int pageSize = 20, int? actorId = null,
        decimal? salaryMin = null, decimal? salaryMax = null,
        short? closeReasonId = null, decimal? finalSalary = null, short[]? competencyIds = null)
        => new { option, id, clientId, positionName, positionTemplateId, recruiterId,
                 open, page, pageSize, actorId, salaryMin, salaryMax, closeReasonId, finalSalary,
                 competencyIds };

    public async Task<(ProcMsg Result, int? Id)> CreateVacancyAsync(VacancyCreateDto dto, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(VacancyFn, VacancyArgs(
            "C", clientId: dto.ClientId, positionName: dto.PositionName,
            positionTemplateId: dto.PositionTemplateId, recruiterId: dto.RecruiterId,
            actorId: actorId, salaryMin: dto.SalaryMin, salaryMax: dto.SalaryMax,
            competencyIds: dto.CompetencyIds));

        return (new ProcMsg(row?.Message, row?.Code), row?.Id);
    }

    /// <summary>
    /// <paramref name="open"/> tiene tres estados y los tres importan: null trae todas, true solo
    /// las abiertas y false solo las cerradas. Antes era un booleano de dos, y por eso la pestaña
    /// Cerradas de la interfaz mostraba todo.
    /// </summary>
    public async Task<IReadOnlyList<VacancyDto>> ListVacanciesAsync(
        int? clientId, int? recruiterId, bool? open, int page, int pageSize)
    {
        using var conn = Open();
        return (await conn.QueryAsync<VacancyDto>(VacancyFn, VacancyArgs(
            "R", clientId: clientId, recruiterId: recruiterId, open: open,
            page: page, pageSize: pageSize))).ToList();
    }

    public async Task<VacancyDto?> GetVacancyAsync(int id)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<VacancyDto>(VacancyFn, VacancyArgs("I", id));
    }

    public async Task<ProcMsg> UpdateVacancyAsync(int id, VacancyUpdateDto dto, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(VacancyFn, VacancyArgs(
            "U", id, positionName: dto.PositionName, recruiterId: dto.RecruiterId, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> SetVacancyOpenAsync(
        int id, bool open, int actorId, short? closeReasonId = null, decimal? finalSalary = null)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            VacancyFn, VacancyArgs("O", id, open: open, actorId: actorId,
                closeReasonId: closeReasonId, finalSalary: finalSalary));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> DeactivateVacancyAsync(int id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            VacancyFn, VacancyArgs("D", id, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    // ---------------------------------------------------------------- vacancy contents

    public async Task<IEnumerable<VacancyCompetencyDto>> ListVacancyCompetenciesAsync(int vacancyId)
    {
        using var conn = Open();
        return await conn.QueryAsync<VacancyCompetencyDto>(
            "SELECT * FROM fn_vacancy_competency_list(@vacancyId)", new { vacancyId });
    }

    public async Task<ProcMsg> SetVacancyCompetenciesAsync(
        int vacancyId, short[] competencyIds, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            "SELECT * FROM fn_vacancy_set_competencies(@vacancyId, @competencyIds, @actorId)",
            new { vacancyId, competencyIds, actorId });

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<IEnumerable<CultureQuestionDto>> ListCultureQuestionsAsync(int vacancyId)
    {
        using var conn = Open();
        return await conn.QueryAsync<CultureQuestionDto>(
            "SELECT * FROM fn_vacancy_culture_question_list(@vacancyId)", new { vacancyId });
    }

    public async Task<ProcMsg> SetCultureQuestionsAsync(int vacancyId, string[] questions, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            "SELECT * FROM fn_vacancy_set_culture_questions(@vacancyId, @questions, @actorId)",
            new { vacancyId, questions, actorId });

        return new ProcMsg(row?.Message, row?.Code);
    }
}
