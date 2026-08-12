using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Topgrading.Api.DTOs.Evaluation;
using Topgrading.Api.Helpers;
using Topgrading.Api.Repositories;

namespace Topgrading.Api.Controllers;

/// <summary>
/// What the recruiter records after the CIDS interview: findings per job, competency scores,
/// answers, the exam mark and the final decision.
///
/// Everything here refuses an application the candidate has not submitted — there is nothing to
/// evaluate before that — and stops once the decision is closed.
/// </summary>
[ApiController]
[Route("api/application/{applicationId:int}/evaluation")]
[Authorize(Policy = AuthPolicy.Staff)]
public sealed class EvaluationController : ApiControllerBase
{
    private readonly EvaluationRepo _repo;
    private readonly AuthRepo _auth;

    public EvaluationController(EvaluationRepo repo, AuthRepo auth)
    {
        _repo = repo;
        _auth = auth;
    }

    // ---------------------------------------------------------------- reads

    /// <summary>
    /// Headline numbers. The average is a guide, never a verdict: the platform does not label
    /// anyone A/B/C, and this is deliberately the only aggregate it computes.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<EvaluationSummaryDto>> Summary(int applicationId)
        => await _repo.SummaryAsync(applicationId) is { } summary
            ? Ok(summary)
            : Problem(ErrorCode.NotFound, "Not found");

    [HttpGet("interviews")]
    public async Task<ActionResult<IEnumerable<InterviewDto>>> Interviews(int applicationId)
        => Ok(await _repo.InterviewsAsync(applicationId));

    /// <summary>
    /// Every competency the vacancy evaluates, scored or not, so the form shows the whole list
    /// from the start instead of growing as the recruiter works.
    /// </summary>
    [HttpGet("scores")]
    public async Task<ActionResult<IEnumerable<CompetencyScoreDto>>> Scores(int applicationId)
        => Ok(await _repo.ScoresAsync(applicationId));

    [HttpGet("answers")]
    public async Task<ActionResult<IEnumerable<CompetencyAnswerDto>>> Answers(int applicationId)
        => Ok(await _repo.AnswersAsync(applicationId));

    [HttpGet("culture")]
    public async Task<ActionResult<IEnumerable<CultureAnswerDto>>> Culture(int applicationId)
        => Ok(await _repo.CultureAnswersAsync(applicationId));

    // ---------------------------------------------------------------- writes

    /// <summary>
    /// The CIDS findings for one job: successes, failures, what the supervisor was like, and
    /// the reason the interview uncovered — which may differ from the one the candidate declared.
    /// </summary>
    [HttpPut("interviews/{jobId:int}")]
    public async Task<IActionResult> SaveInterview(
        int applicationId, int jobId, [FromBody] SaveInterviewDto dto)
    {
        var result = await _repo.SaveInterviewAsync(applicationId, jobId, dto, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.InterviewSaved, AuditEntity.Application, applicationId, ClientIp);

        return Ok(new { message = result.Message });
    }

    [HttpPut("scores")]
    public async Task<IActionResult> SetScores(int applicationId, [FromBody] SetScoresDto dto)
    {
        var (result, scored) = await _repo.SetScoresAsync(applicationId, dto.Scores, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId, AuditAction.ScoresSaved, AuditEntity.Application, applicationId, ClientIp);

        return Ok(new { message = result.Message, scored });
    }

    [HttpPut("answers")]
    public async Task<IActionResult> SetAnswers(int applicationId, [FromBody] SetAnswersDto dto)
    {
        var result = await _repo.SetAnswersAsync(applicationId, dto.Answers, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        return Ok(new { message = result.Message });
    }

    [HttpPut("culture")]
    public async Task<IActionResult> SetCultureAnswers(
        int applicationId, [FromBody] SetCultureAnswersDto dto)
    {
        var result = await _repo.SetCultureAnswersAsync(applicationId, dto.Answers, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        return Ok(new { message = result.Message });
    }

    [HttpPut("exam")]
    public async Task<IActionResult> SaveExam(int applicationId, [FromBody] SaveExamDto dto)
    {
        var result = await _repo.SaveExamAsync(applicationId, dto.ExamScore, CurrentUserId);
        if (!Succeeded(result)) return Problem(result);

        return Ok(new { message = result.Message });
    }

    /// <summary>
    /// Closes the process. The written reason is mandatory because the platform never labels
    /// anyone A/B/C — it is the only record of why the decision went the way it did.
    /// </summary>
    [HttpPost("decision")]
    public async Task<IActionResult> Decide(int applicationId, [FromBody] DecideDto dto)
    {
        var result = await _repo.DecideAsync(
            applicationId, dto.Accepted!.Value, dto.Reason, CurrentUserId);

        if (!Succeeded(result)) return Problem(result);

        await _auth.WriteAuditAsync(
            CurrentUserId,
            dto.Accepted!.Value ? AuditAction.CandidateAccepted : AuditAction.CandidateRejected,
            AuditEntity.Application, applicationId, ClientIp);

        return Ok(new { message = result.Message });
    }
}
