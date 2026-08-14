using System.Text.Json;
using Dapper;
using Npgsql;
using Topgrading.Api.DTOs.Evaluation;

namespace Topgrading.Api.Repositories;

/// <summary>
/// What the recruiter records after the CIDS interview. Every write goes through the same
/// database guard, which refuses an application the candidate has not submitted yet and one
/// whose decision is already closed.
/// </summary>
public sealed class EvaluationRepo
{
    private readonly string _cs;

    public EvaluationRepo(IConfiguration cfg) => _cs = cfg.GetConnectionString("DefaultConnection")!;

    private NpgsqlConnection Open() => new(_cs);

    // ---------------------------------------------------------------- the evaluation screen

    /// <summary>So the list endpoints can answer 404 instead of an empty array for any id.</summary>
    public async Task<bool> ExistsAsync(int applicationId)
    {
        using var conn = Open();
        return await conn.QuerySingleAsync<bool>(
            "SELECT fn_evaluation_exists(@applicationId)", new { applicationId });
    }

    public async Task<EvaluationSummaryDto?> SummaryAsync(int applicationId)
    {
        using var conn = Open();
        return await conn.QueryFirstOrDefaultAsync<EvaluationSummaryDto>(
            "SELECT * FROM fn_evaluation_summary(@applicationId)", new { applicationId });
    }

    public async Task<IReadOnlyList<InterviewDto>> InterviewsAsync(int applicationId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<InterviewDto>(
            "SELECT * FROM fn_evaluation_interview_list(@applicationId)", new { applicationId })).ToList();
    }

    public async Task<IReadOnlyList<CompetencyScoreDto>> ScoresAsync(int applicationId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<CompetencyScoreDto>(
            "SELECT * FROM fn_evaluation_score_list(@applicationId)", new { applicationId })).ToList();
    }

    public async Task<IReadOnlyList<CompetencyAnswerDto>> AnswersAsync(int applicationId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<CompetencyAnswerDto>(
            "SELECT * FROM fn_evaluation_answer_list(@applicationId)", new { applicationId })).ToList();
    }

    public async Task<IReadOnlyList<CultureAnswerDto>> CultureAnswersAsync(int applicationId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<CultureAnswerDto>(
            "SELECT * FROM fn_evaluation_culture_list(@applicationId)", new { applicationId })).ToList();
    }

    public async Task<IReadOnlyList<ReferenceCheckDto>> ReferenceChecksAsync(int applicationId)
    {
        using var conn = Open();
        return (await conn.QueryAsync<ReferenceCheckDto>(
            "SELECT * FROM fn_evaluation_reference_checks(@applicationId)", new { applicationId })).ToList();
    }

    // ---------------------------------------------------------------- writes

    public async Task<ProcMsg> SaveReferenceCheckAsync(
        int applicationId, int jobId, SaveReferenceCheckDto dto, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            @"SELECT * FROM fn_evaluation_save_reference_check(@applicationId, @jobId, @outcomeCode,
                @contactedAt, @verifiedRatingCode, @verifiedPosition, @verifiedDatesMatch,
                @notes, @actorId)",
            new
            {
                applicationId, jobId, actorId,
                outcomeCode         = dto.OutcomeCode,
                contactedAt         = dto.ContactedAt,
                verifiedRatingCode  = dto.VerifiedRatingCode,
                verifiedPosition    = dto.VerifiedPosition,
                verifiedDatesMatch  = dto.VerifiedDatesMatch,
                notes               = dto.Notes
            }))!;
    }

    public async Task<ProcMsg> SaveInterviewAsync(
        int applicationId, int jobId, SaveInterviewDto dto, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            @"SELECT * FROM fn_evaluation_save_interview(@applicationId, @jobId, @successes,
                @failures, @supervisorStrengths, @supervisorWeaknesses, @overallPerformance,
                @realLeavingReason, @actorId)",
            new
            {
                applicationId, jobId, actorId,
                successes            = dto.Successes,
                failures             = dto.Failures,
                supervisorStrengths  = dto.SupervisorStrengths,
                supervisorWeaknesses = dto.SupervisorWeaknesses,
                overallPerformance   = dto.OverallPerformance,
                realLeavingReason    = dto.RealLeavingReason
            }))!;
    }

    /// <summary>Upsert per competency, so saving the same screen twice changes nothing.</summary>
    public async Task<(ProcMsg Result, long Scored)> SetScoresAsync(
        int applicationId, IReadOnlyList<ScoreEntryDto> scores, int actorId)
    {
        var payload = Jsonb(scores.Select(s => new { competency_id = s.CompetencyId, score = s.Score }));

        using var conn = Open();
        var row = await conn.QueryFirstOrDefaultAsync<ScoreRow>(
            "SELECT * FROM fn_evaluation_set_scores(@applicationId, @payload::jsonb, @actorId)",
            new { applicationId, payload, actorId });

        return (new ProcMsg(row?.Message, row?.Code), row?.Scored ?? 0);
    }

    public async Task<ProcMsg> SetAnswersAsync(
        int applicationId, IReadOnlyList<AnswerEntryDto> answers, int actorId)
    {
        var payload = Jsonb(answers.Select(a => new { question_id = a.QuestionId, answer_text = a.AnswerText }));

        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_evaluation_set_answers(@applicationId, @payload::jsonb, @actorId)",
            new { applicationId, payload, actorId }))!;
    }

    public async Task<ProcMsg> SetCultureAnswersAsync(
        int applicationId, IReadOnlyList<CultureAnswerEntryDto> answers, int actorId)
    {
        var payload = Jsonb(answers.Select(a => new { question_id = a.QuestionId, answer_text = a.AnswerText }));

        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_evaluation_set_culture_answers(@applicationId, @payload::jsonb, @actorId)",
            new { applicationId, payload, actorId }))!;
    }

    public async Task<ProcMsg> SaveExamAsync(int applicationId, short? examScore, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_evaluation_save_exam(@applicationId, @examScore, @actorId)",
            new { applicationId, examScore, actorId }))!;
    }

    public async Task<ProcMsg> DecideAsync(int applicationId, bool accepted, string reason, int actorId)
    {
        using var conn = Open();
        return (await conn.QueryFirstOrDefaultAsync<ProcMsg>(
            "SELECT * FROM fn_evaluation_decide(@applicationId, @accepted, @reason, @actorId)",
            new { applicationId, accepted, reason, actorId }))!;
    }

    /// <summary>The three set-operations hand their payload to SQL the same way.</summary>
    private static string Jsonb<T>(IEnumerable<T> items) => JsonSerializer.Serialize(items);

    private sealed record ScoreRow(string? Message, int? Code, long? Scored);
}
