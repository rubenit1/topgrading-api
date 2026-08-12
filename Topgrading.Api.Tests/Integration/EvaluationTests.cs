using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

[Collection(nameof(ApiCollection))]
public sealed class EvaluationTests
{
    private readonly ApiFixture _fixture;

    public EvaluationTests(ApiFixture fixture) => _fixture = fixture;

    // ---------------------------------------------------------------- access control

    [Theory]
    [InlineData("GET",  "")]
    [InlineData("GET",  "/scores")]
    [InlineData("GET",  "/interviews")]
    [InlineData("GET",  "/answers")]
    [InlineData("GET",  "/culture")]
    [InlineData("PUT",  "/scores")]
    [InlineData("PUT",  "/answers")]
    [InlineData("PUT",  "/culture")]
    [InlineData("PUT",  "/exam")]
    [InlineData("PUT",  "/interviews/1")]
    [InlineData("POST", "/decision")]
    public async Task Anonymous_and_candidate_callers_are_refused(string method, string path)
    {
        // The evaluation is the recruiter's judgement about the candidate. They never see it.
        var anonymous = await SendAsync(_fixture.CreateAnonymousClient(), method, path);
        var candidate = await SendAsync(_fixture.CreateClientFor(RoleCode.Candidate), method, path);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, candidate.StatusCode);
    }

    // ---------------------------------------------------------------- before the form arrives

    [Fact]
    public async Task Nothing_can_be_evaluated_before_the_candidate_submits()
    {
        // There is nothing to judge yet, and a score recorded now would describe a form the
        // candidate is still editing.
        var (staff, applicationId, _) = await SeedAsync(submitted: false);

        var scores = await staff.PutAsJsonAsync($"{Url(applicationId)}/scores",
            new { scores = new[] { new { competencyId = await AnyCompetencyAsync(applicationId), score = 4 } } });
        var exam   = await staff.PutAsJsonAsync($"{Url(applicationId)}/exam", new { examScore = 80 });

        Assert.Equal(HttpStatusCode.Conflict, scores.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, exam.StatusCode);

        var summary = await staff.GetFromJsonAsync<SummaryBody>(Url(applicationId));
        Assert.False(summary!.Editable);
    }

    [Fact]
    public async Task An_unknown_application_returns_not_found()
    {
        var staff = await StaffClientAsync();

        var response = await staff.GetAsync("/api/application/999999/evaluation");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------------------------------------------------------------- the evaluation screen

    [Fact]
    public async Task The_score_sheet_lists_every_competency_of_the_vacancy_from_the_start()
    {
        var (staff, applicationId, _) = await SeedAsync();

        var scores = await staff.GetFromJsonAsync<ScoreBody[]>($"{Url(applicationId)}/scores");

        // Scoped to the seeded numbering: catalogue tests in this collection attach their own
        // competencies to the executive template, so a raw count depends on execution order.
        var seeded = scores!.Where(s => s.Number is >= 1 and <= 50).ToArray();
        Assert.Equal(29, seeded.Length);
        Assert.All(scores, s => Assert.Null(s.Score)); // unscored, not absent
    }

    [Fact]
    public async Task The_interview_sheet_lists_the_jobs_with_what_the_candidate_declared()
    {
        var (staff, applicationId, _) = await SeedAsync();

        var interviews = await staff.GetFromJsonAsync<InterviewBody[]>($"{Url(applicationId)}/interviews");

        var interview = Assert.Single(interviews!);
        Assert.Equal("ACME", interview.CompanyName);
        Assert.Equal("A", interview.DeclaredReasonCode);
        Assert.Null(interview.RealLeavingReason);
    }

    // ---------------------------------------------------------------- CIDS

    [Fact]
    public async Task The_findings_of_an_interview_are_recorded_and_corrected()
    {
        var (staff, applicationId, _) = await SeedAsync();
        var jobId = await JobIdAsync(applicationId);

        await staff.PutAsJsonAsync($"{Url(applicationId)}/interviews/{jobId}",
            new { successes = "Cumplió metas", realLeavingReason = "Salario" });
        var corrected = await staff.PutAsJsonAsync($"{Url(applicationId)}/interviews/{jobId}",
            new { successes = "Cumplió metas y superó la cuota", realLeavingReason = "Conflicto con su jefe" });

        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);

        var interviews = await staff.GetFromJsonAsync<InterviewBody[]>($"{Url(applicationId)}/interviews");
        var interview  = Assert.Single(interviews!);

        // The reason the interview uncovered may differ from the one the candidate declared.
        Assert.Equal("Conflicto con su jefe", interview.RealLeavingReason);
        Assert.Equal("A", interview.DeclaredReasonCode);
    }

    [Fact]
    public async Task Findings_cannot_be_filed_against_another_candidates_job()
    {
        // A mistyped id would otherwise record one person's employer under another's interview.
        var (staff, applicationId, _) = await SeedAsync();
        var (_, otherApplication, _)  = await SeedAsync();
        var foreignJob = await JobIdAsync(otherApplication);

        var response = await staff.PutAsJsonAsync($"{Url(applicationId)}/interviews/{foreignJob}",
            new { successes = "x" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------------------------------------------------------------- scores

    [Fact]
    public async Task Scores_are_saved_and_saving_the_same_sheet_again_changes_nothing()
    {
        var (staff, applicationId, _) = await SeedAsync();
        var competencies = await CompetenciesAsync(applicationId);
        var sheet = new { scores = competencies.Take(5).Select(c => new { competencyId = c, score = 4 }) };

        var first  = await staff.PutAsJsonAsync($"{Url(applicationId)}/scores", sheet);
        var second = await staff.PutAsJsonAsync($"{Url(applicationId)}/scores", sheet);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var stored = await QuerySingleAsync<int>(
            "SELECT count(*) FROM application_competency_score WHERE application_id = @applicationId",
            new { applicationId });
        Assert.Equal(5, stored);
    }

    [Fact]
    public async Task A_score_can_be_corrected_without_creating_a_second_row()
    {
        var (staff, applicationId, _) = await SeedAsync();
        var competency = await AnyCompetencyAsync(applicationId);

        await staff.PutAsJsonAsync($"{Url(applicationId)}/scores",
            new { scores = new[] { new { competencyId = competency, score = 2 } } });
        await staff.PutAsJsonAsync($"{Url(applicationId)}/scores",
            new { scores = new[] { new { competencyId = competency, score = 5 } } });

        var score = await QuerySingleAsync<short>(
            @"SELECT score FROM application_competency_score
               WHERE application_id = @applicationId AND competency_id = @competency",
            new { applicationId, competency });

        Assert.Equal(5, score);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task A_score_outside_one_to_five_is_rejected(int score)
    {
        var (staff, applicationId, _) = await SeedAsync();

        var response = await staff.PutAsJsonAsync($"{Url(applicationId)}/scores",
            new { scores = new[] { new { competencyId = await AnyCompetencyAsync(applicationId), score } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_range_guard_holds_in_the_database_on_its_own()
    {
        // The DTO catches it first over HTTP, so the SQL branch would otherwise never run.
        var (_, applicationId, _) = await SeedAsync();
        var competency = await AnyCompetencyAsync(applicationId);

        var code = await QuerySingleAsync<int?>(
            @"SELECT code FROM fn_evaluation_set_scores(@applicationId,
                jsonb_build_array(jsonb_build_object('competency_id', @competency, 'score', 9)), 1)",
            new { applicationId, competency });

        Assert.Equal(ErrorCode.BusinessRule, code);
    }

    [Fact]
    public async Task A_competency_the_vacancy_does_not_evaluate_is_rejected()
    {
        var (staff, applicationId, _) = await SeedAsync();
        var outsider = await QuerySingleAsync<short>(
            @"SELECT c.id FROM competency c
               WHERE c.active AND c.id NOT IN (
                     SELECT vc.competency_id FROM vacancy_competency vc
                       JOIN application a ON a.vacancy_id = vc.vacancy_id
                      WHERE a.id = @applicationId)
               LIMIT 1", new { applicationId });

        var response = await staff.PutAsJsonAsync($"{Url(applicationId)}/scores",
            new { scores = new[] { new { competencyId = outsider, score = 4 } } });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_average_covers_only_what_has_actually_been_scored()
    {
        var (staff, applicationId, _) = await SeedAsync();
        var competencies = await CompetenciesAsync(applicationId);

        await staff.PutAsJsonAsync($"{Url(applicationId)}/scores", new
        {
            scores = new[]
            {
                new { competencyId = competencies[0], score = 4 },
                new { competencyId = competencies[1], score = 2 }
            }
        });

        var summary = await staff.GetFromJsonAsync<SummaryBody>(Url(applicationId));

        // The total is whatever the vacancy carries; what matters is that the average covers
        // only the two that were actually scored, not the rest.
        Assert.True(summary!.CompetencyTotal >= 29);
        Assert.Equal(2, summary.CompetencyScored);
        Assert.Equal(3.00m, summary.CompetencyAverage);
    }

    // ---------------------------------------------------------------- answers

    [Fact]
    public async Task Competency_answers_are_saved_against_their_question()
    {
        var (staff, applicationId, _) = await SeedAsync(withQuestions: true);
        var questions = await staff.GetFromJsonAsync<AnswerBody[]>($"{Url(applicationId)}/answers");
        var question  = questions!.First();

        var response = await staff.PutAsJsonAsync($"{Url(applicationId)}/answers", new
        {
            answers = new[] { new { questionId = question.QuestionId, answerText = "Contó un caso concreto." } }
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var stored = await staff.GetFromJsonAsync<AnswerBody[]>($"{Url(applicationId)}/answers");
        Assert.Equal("Contó un caso concreto.",
                     stored!.Single(a => a.QuestionId == question.QuestionId).AnswerText);
    }

    [Fact]
    public async Task A_question_from_another_vacancy_is_rejected()
    {
        var (staff, applicationId, _) = await SeedAsync(withQuestions: true);
        var foreign = await QuerySingleAsync<short>(
            @"SELECT q.id FROM competency_question q
               WHERE q.active AND q.competency_id NOT IN (
                     SELECT vc.competency_id FROM vacancy_competency vc
                       JOIN application a ON a.vacancy_id = vc.vacancy_id
                      WHERE a.id = @applicationId)
               LIMIT 1", new { applicationId });

        var response = await staff.PutAsJsonAsync($"{Url(applicationId)}/answers",
            new { answers = new[] { new { questionId = foreign, answerText = "x" } } });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Culture_answers_are_saved_against_the_vacancy_questions()
    {
        var (staff, applicationId, vacancyId) = await SeedAsync(withCultureQuestions: true);
        var questions = await staff.GetFromJsonAsync<CultureBody[]>($"{Url(applicationId)}/culture");

        Assert.Equal(2, questions!.Length);

        var response = await staff.PutAsJsonAsync($"{Url(applicationId)}/culture", new
        {
            answers = new[] { new { questionId = questions[0].QuestionId, answerText = "Prefiere equipos chicos." } }
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var stored = await staff.GetFromJsonAsync<CultureBody[]>($"{Url(applicationId)}/culture");
        Assert.Equal("Prefiere equipos chicos.", stored![0].AnswerText);
    }

    // ---------------------------------------------------------------- exam and decision

    [Fact]
    public async Task The_exam_mark_is_saved_and_can_be_cleared()
    {
        var (staff, applicationId, _) = await SeedAsync();

        await staff.PutAsJsonAsync($"{Url(applicationId)}/exam", new { examScore = 85 });
        var summary = await staff.GetFromJsonAsync<SummaryBody>(Url(applicationId));
        Assert.Equal((short)85, summary!.ExamScore);

        await staff.PutAsJsonAsync($"{Url(applicationId)}/exam", new { examScore = (int?)null });
        var cleared = await staff.GetFromJsonAsync<SummaryBody>(Url(applicationId));
        Assert.Null(cleared!.ExamScore);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task An_exam_mark_outside_zero_to_hundred_is_rejected(int mark)
    {
        var (staff, applicationId, _) = await SeedAsync();

        var response = await staff.PutAsJsonAsync($"{Url(applicationId)}/exam", new { examScore = mark });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_decision_without_a_written_reason_is_refused()
    {
        // The platform never labels anyone A/B/C, so the reason is the only record of why.
        var (staff, applicationId, _) = await SeedAsync();

        var response = await staff.PostAsJsonAsync($"{Url(applicationId)}/decision",
            new { accepted = true, reason = "  " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_reason_guard_holds_in_the_database_on_its_own()
    {
        var (_, applicationId, _) = await SeedAsync();

        var code = await QuerySingleAsync<int?>(
            "SELECT code FROM fn_evaluation_decide(@applicationId, true, '   ', 1)",
            new { applicationId });

        Assert.Equal(ErrorCode.BusinessRule, code);
    }

    [Fact]
    public async Task Closing_the_process_records_the_decision_and_freezes_the_evaluation()
    {
        var (staff, applicationId, _) = await SeedAsync();

        var decided = await staff.PostAsJsonAsync($"{Url(applicationId)}/decision",
            new { accepted = false, reason = "No alcanza el nivel de gestión que pide el puesto." });
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);

        var summary = await staff.GetFromJsonAsync<SummaryBody>(Url(applicationId));
        Assert.Equal("REJECTED", summary!.StatusCode);
        Assert.False(summary.Editable);
        Assert.NotNull(summary.DecidedAt);
        Assert.False(string.IsNullOrEmpty(summary.DecidedByName));

        // Nothing more is recorded against a closed process.
        var afterwards = await staff.PutAsJsonAsync($"{Url(applicationId)}/exam", new { examScore = 90 });
        Assert.Equal(HttpStatusCode.Conflict, afterwards.StatusCode);
    }

    [Fact]
    public async Task Closing_the_process_is_written_to_the_audit_trail()
    {
        var staffId = await SeedStaffAsync();
        var staff   = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);
        var applicationId = await SeedApplicationAsync(staff, submitted: true);

        await staff.PostAsJsonAsync($"{Url(applicationId)}/decision",
            new { accepted = true, reason = "Cumple el perfil y las referencias confirman su trayectoria." });

        var audited = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action AND entity_id = @applicationId AND app_user_id = @staffId",
            new { action = AuditAction.CandidateAccepted, applicationId, staffId });

        Assert.Equal(1, audited);
    }

    // ---------------------------------------------------------------- helpers

    private static string Url(int applicationId) => $"/api/application/{applicationId}/evaluation";

    private Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), $"{Url(1)}{path}");

        if (method is "PUT" or "POST")
            request.Content = JsonContent.Create(new
            {
                scores = new[] { new { competencyId = 1, score = 4 } },
                answers = new[] { new { questionId = 1, answerText = "x" } },
                examScore = 50, accepted = true, reason = "Una razón suficientemente larga.",
                successes = "x"
            });

        return client.SendAsync(request);
    }

    private async Task<(HttpClient Staff, int ApplicationId, int VacancyId)> SeedAsync(
        bool submitted = true, bool withQuestions = false, bool withCultureQuestions = false)
    {
        var staff = await StaffClientAsync();
        var applicationId = await SeedApplicationAsync(staff, submitted, withQuestions, withCultureQuestions);
        var vacancyId = await QuerySingleAsync<int>(
            "SELECT vacancy_id FROM application WHERE id = @applicationId", new { applicationId });

        return (staff, applicationId, vacancyId);
    }

    private async Task<int> SeedApplicationAsync(
        HttpClient staff, bool submitted,
        bool withQuestions = false, bool withCultureQuestions = false)
    {
        var client = await staff.PostAsJsonAsync("/api/client",
            new { name = $"Cliente {Guid.NewGuid():N}"[..24] });
        var clientId = (await client.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var templateId  = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedStaffAsync();

        var vacancy = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Gerente", positionTemplateId = templateId, recruiterId
        });
        var vacancyId = (await vacancy.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        if (withCultureQuestions)
        {
            await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
                new { questions = new[] { "¿Qué ambiente te funciona mejor?", "¿Qué valores no negocias?" } });
        }

        if (withQuestions)
        {
            // Two questions on the first competency the vacancy evaluates.
            await ExecuteAsync(
                @"INSERT INTO competency_question (competency_id, question_text, sort_order)
                  SELECT vc.competency_id, 'Cuénteme de una vez en que…', 1
                    FROM vacancy_competency vc WHERE vc.vacancy_id = @vacancyId
                   ORDER BY vc.competency_id LIMIT 1
                  ON CONFLICT DO NOTHING", new { vacancyId });
        }

        var enrolled = await staff.PostAsJsonAsync("/api/candidate/enrol", new
        {
            nationalId = string.Concat(Enumerable.Range(0, 13).Select(_ => Random.Shared.Next(10).ToString())),
            fullName = "Ana López", email = $"cand-{Guid.NewGuid():N}@example.com", vacancyId
        });
        var applicationId = (await enrolled.Content.ReadFromJsonAsync<EnrolBody>())!.ApplicationId;

        await ExecuteAsync(
            @"INSERT INTO job (application_id, sort_order, company_name, position_name, start_date,
                               end_date, monthly_salary, leaving_reason_code, supervisor_rating_code,
                               supervisor_name, supervisor_title, supervisor_phone)
              VALUES (@applicationId, 1, 'ACME', 'Analista', '2020-01-01', '2022-01-01', 5000,
                      'A', '5', 'Jefe Anterior', 'Gerente', '5555-5555')",
            new { applicationId });

        if (submitted)
        {
            await ExecuteAsync(
                @"UPDATE application SET submitted_at = now(),
                      status_id = (SELECT id FROM application_status WHERE code = 'INTERVIEWING')
                   WHERE id = @applicationId", new { applicationId });
        }

        return applicationId;
    }

    private async Task<HttpClient> StaffClientAsync() =>
        _fixture.CreateClientFor(RoleCode.Recruiter, await SeedStaffAsync());

    private async Task<int> SeedStaffAsync() =>
        await QuerySingleAsync<int>(
            @"INSERT INTO app_user (full_name, email, password_hash, role_id)
              SELECT 'Staff', @email, 'x', r.id FROM role r WHERE r.code = 'RECRUITER'
              RETURNING id", new { email = $"staff-{Guid.NewGuid():N}@example.com" });

    private async Task<short> AnyCompetencyAsync(int applicationId) =>
        (await CompetenciesAsync(applicationId))[0];

    private async Task<short[]> CompetenciesAsync(int applicationId)
    {
        using var connection = _fixture.OpenConnection();
        return (await connection.QueryAsync<short>(
            @"SELECT vc.competency_id FROM vacancy_competency vc
                JOIN application a ON a.vacancy_id = vc.vacancy_id
               WHERE a.id = @applicationId ORDER BY vc.competency_id",
            new { applicationId })).ToArray();
    }

    private async Task<int> JobIdAsync(int applicationId) =>
        await QuerySingleAsync<int>(
            "SELECT id FROM job WHERE application_id = @applicationId LIMIT 1", new { applicationId });

    private async Task ExecuteAsync(string sql, object? args = null)
    {
        using var connection = _fixture.OpenConnection();
        await connection.ExecuteAsync(sql, args);
    }

    private async Task<T> QuerySingleAsync<T>(string sql, object? args = null)
    {
        using var connection = _fixture.OpenConnection();
        return await connection.QuerySingleAsync<T>(sql, args);
    }

    private sealed record SummaryBody(
        long CompetencyTotal, long CompetencyScored, decimal? CompetencyAverage,
        short? ExamScore, string? DecisionReason, DateTime? DecidedAt, string? DecidedByName,
        string StatusCode, bool Editable);

    private sealed record ScoreBody(short CompetencyId, short Number, string Name, short? Score);
    private sealed record InterviewBody(int JobId, string CompanyName, string DeclaredReasonCode,
                                        string? Successes, string? RealLeavingReason);
    private sealed record AnswerBody(short QuestionId, string QuestionText, string? AnswerText);
    private sealed record CultureBody(int QuestionId, string QuestionText, string? AnswerText);
    private sealed record EnrolBody(int CandidateId, int ApplicationId);
    private sealed record CreatedBody(int Id, string Message);
}
