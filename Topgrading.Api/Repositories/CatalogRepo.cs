using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Competency;
using Topgrading.Api.DTOs.PositionTemplate;
using Topgrading.Api.DTOs.University;

namespace Topgrading.Api.Repositories;

/// <summary>
/// Competency catalogue, question bank, position templates, university catalogue,
/// and the read-only lookup lists.
/// The option travels as text with an explicit cast, so the call never depends on how the
/// driver happens to map a CLR char.
/// </summary>
public sealed class CatalogRepo
{
    private const string CompetencyFn =
        "SELECT * FROM fn_crud_competency(@option::char(1), @id, @number, @name, @definition, "
      + "@categoryName, @trainabilityCode, @includeInactive, @actorId)";

    private const string QuestionFn =
        "SELECT * FROM fn_crud_competency_question(@option::char(1), @id, @competencyId, "
      + "@questionText, @actorId)";

    private const string TemplateFn =
        "SELECT * FROM fn_crud_position_template(@option::char(1), @id, @name, @actorId)";

    private const string UniversityFn =
        "SELECT * FROM fn_crud_university(@option::char(1), @id::smallint, @name::varchar, @includeInactive::boolean, @actorId::integer)";

    private readonly string _cs;

    public CatalogRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    // ---------------------------------------------------------------- competencies

    private static object CompetencyArgs(
        string option, short? id = null, short? number = null, string? name = null,
        string? definition = null, string? categoryName = null, string? trainabilityCode = null,
        bool includeInactive = false, int? actorId = null)
        => new { option, id, number, name, definition, categoryName, trainabilityCode,
                 includeInactive, actorId };

    public async Task<(ProcMsg Result, short? Id)> CreateCompetencyAsync(
        CompetencyCreateDto dto, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(CompetencyFn, CompetencyArgs(
            "C", number: dto.Number, name: dto.Name, definition: dto.Definition,
            categoryName: dto.CategoryName, trainabilityCode: dto.TrainabilityCode,
            actorId: actorId));

        return (new ProcMsg(row?.Message, row?.Code), (short?)row?.Id);
    }

    public async Task<IEnumerable<CompetencyDto>> ListCompetenciesAsync(bool includeInactive)
    {
        using var conn = Open();
        return await conn.QueryAsync<CompetencyDto>(
            CompetencyFn, CompetencyArgs("R", includeInactive: includeInactive));
    }

    public async Task<CompetencyDto?> GetCompetencyAsync(short id)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<CompetencyDto>(
            CompetencyFn, CompetencyArgs("I", id));
    }

    public async Task<ProcMsg> UpdateCompetencyAsync(short id, CompetencyUpdateDto dto, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(CompetencyFn, CompetencyArgs(
            "U", id, dto.Number, dto.Name, dto.Definition, dto.CategoryName,
            dto.TrainabilityCode, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> DeactivateCompetencyAsync(short id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            CompetencyFn, CompetencyArgs("D", id, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> ReactivateCompetencyAsync(short id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            CompetencyFn, CompetencyArgs("A", id, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    // ---------------------------------------------------------------- question bank

    private static object QuestionArgs(
        string option, short? id = null, short? competencyId = null,
        string? questionText = null, int? actorId = null)
        => new { option, id, competencyId, questionText, actorId };

    public async Task<(ProcMsg Result, short? Id)> CreateQuestionAsync(
        short competencyId, string questionText, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            QuestionFn, QuestionArgs("C", competencyId: competencyId,
                                     questionText: questionText, actorId: actorId));

        return (new ProcMsg(row?.Message, row?.Code), (short?)row?.Id);
    }

    public async Task<IEnumerable<CompetencyQuestionDto>> ListQuestionsAsync(short? competencyId)
    {
        using var conn = Open();
        return await conn.QueryAsync<CompetencyQuestionDto>(
            QuestionFn, QuestionArgs("R", competencyId: competencyId));
    }

    public async Task<ProcMsg> UpdateQuestionAsync(short id, string questionText, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            QuestionFn, QuestionArgs("U", id, questionText: questionText, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> DeactivateQuestionAsync(short id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            QuestionFn, QuestionArgs("D", id, actorId: actorId));

        return new ProcMsg(row?.Message, row?.Code);
    }

    // ---------------------------------------------------------------- templates

    public async Task<IEnumerable<PositionTemplateDto>> ListTemplatesAsync()
    {
        using var conn = Open();
        return await conn.QueryAsync<PositionTemplateDto>(
            TemplateFn, new { option = "R", id = (short?)null, name = (string?)null, actorId = (int?)null });
    }

    public async Task<PositionTemplateDto?> GetTemplateAsync(short id)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<PositionTemplateDto>(
            TemplateFn, new { option = "I", id, name = (string?)null, actorId = (int?)null });
    }

    public async Task<ProcMsg> RenameTemplateAsync(short id, string name, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            TemplateFn, new { option = "U", id, name, actorId });

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<IEnumerable<TemplateCompetencyDto>> ListTemplateCompetenciesAsync(short templateId)
    {
        using var conn = Open();
        return await conn.QueryAsync<TemplateCompetencyDto>(
            "SELECT * FROM fn_position_template_competency_list(@templateId)", new { templateId });
    }

    public async Task<ProcMsg> SetTemplateCompetenciesAsync(
        short templateId, short[] competencyIds, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            "SELECT * FROM fn_position_template_set_competencies(@templateId, @competencyIds, @actorId)",
            new { templateId, competencyIds, actorId });

        return new ProcMsg(row?.Message, row?.Code);
    }

    // ---------------------------------------------------------------- universities

    public async Task<(ProcMsg Result, short? Id)> CreateUniversityAsync(
        UniversityCreateDto dto, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            UniversityFn, new { option = "C", id = (short?)null, name = dto.Name, includeInactive = false, actorId });

        return (new ProcMsg(row?.Message, row?.Code), (short?)row?.Id);
    }

    public async Task<IEnumerable<UniversityDto>> ListUniversitiesAsync(bool includeInactive)
    {
        using var conn = Open();
        return await conn.QueryAsync<UniversityDto>(
            UniversityFn, new { option = "R", id = (short?)null, name = (string?)null, includeInactive, actorId = (int?)null });
    }

    public async Task<UniversityDto?> GetUniversityAsync(short id, bool includeInactive = false)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<UniversityDto>(
            UniversityFn, new { option = "I", id, name = (string?)null, includeInactive, actorId = (int?)null });
    }

    public async Task<ProcMsg> UpdateUniversityAsync(short id, UniversityUpdateDto dto, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            UniversityFn, new { option = "U", id, name = dto.Name, includeInactive = false, actorId });

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> DeactivateUniversityAsync(short id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            UniversityFn, new { option = "D", id, name = (string?)null, includeInactive = false, actorId });

        return new ProcMsg(row?.Message, row?.Code);
    }

    public async Task<ProcMsg> ReactivateUniversityAsync(short id, int actorId)
    {
        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<MutationRow>(
            UniversityFn, new { option = "A", id, name = (string?)null, includeInactive = false, actorId });

        return new ProcMsg(row?.Message, row?.Code);
    }

    // ---------------------------------------------------------------- lookup lists

    public async Task<IEnumerable<CatalogItemDto>> ListCatalogAsync(string catalog)
    {
        using var conn = Open();
        return await conn.QueryAsync<CatalogItemDto>(
            "SELECT * FROM fn_catalog_list(@catalog)", new { catalog });
    }

    public async Task<IEnumerable<EducationLevelStatusDto>> ListEducationLevelStatusesAsync(short? levelId = null)
    {
        using var conn = Open();
        return await conn.QueryAsync<EducationLevelStatusDto>(
            "SELECT * FROM fn_education_level_status_list(@levelId)", new { levelId });
    }
}
