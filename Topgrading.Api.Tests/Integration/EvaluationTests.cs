using System.Net;
using System.Net.Http.Json;
using Dapper;
using Topgrading.Api.Helpers;

namespace Topgrading.Api.Tests.Integration;

public sealed class EvaluationTests : IntegrationTest
{
    public EvaluationTests(ApiFixture fixture) : base(fixture) { }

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

        // Its own code: telling the recruiter "frozen" when the truth is "not sent yet" would
        // send them looking in the wrong place.
        var problem = await scores.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.NotSubmittedYet, problem!.ErrorCode);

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
        var staffId = await SeedUserAsync(RoleCode.Recruiter);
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

    // ---------------------------------------------------------------- concurrency and edges

    [Fact]
    public async Task Two_simultaneous_decisions_leave_one_outcome()
    {
        // Both used to succeed: the guard read the status without a lock, so one accepted and
        // the other rejected, the first outcome was overwritten, and the audit trail ended up
        // with two contradictory events for the same person.
        var (staff, applicationId, _) = await SeedAsync();

        var both = await Task.WhenAll(
            staff.PostAsJsonAsync($"{Url(applicationId)}/decision",
                new { accepted = true,  reason = "Cumple el perfil con holgura." }),
            staff.PostAsJsonAsync($"{Url(applicationId)}/decision",
                new { accepted = false, reason = "No alcanza el nivel que pide el puesto." }));

        // The loser must be told the decision is closed. It used to be told 404, because the
        // guard re-checked a join whose other side was already stale.
        var statuses = string.Join(", ", both.Select(r => (int)r.StatusCode));
        Assert.True(both.Count(r => r.StatusCode == HttpStatusCode.OK) == 1, statuses);
        Assert.True(both.Count(r => r.StatusCode == HttpStatusCode.Conflict) == 1, statuses);

        var decisions = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE entity_id = @applicationId
                 AND action IN (@accepted, @rejected)",
            new { applicationId, accepted = AuditAction.CandidateAccepted,
                  rejected = AuditAction.CandidateRejected });
        Assert.Equal(1, decisions);
    }

    [Fact]
    public async Task A_closed_process_cannot_be_walked_back_into_an_open_status()
    {
        // A signed decision sitting under an open status would be editable again, and the
        // reason overwritable.
        var (staff, applicationId, _) = await SeedAsync();

        await staff.PostAsJsonAsync($"{Url(applicationId)}/decision",
            new { accepted = true, reason = "Referencias confirman su trayectoria." });

        var reopened = await staff.PutAsJsonAsync($"/api/application/{applicationId}/status",
            new { statusCode = "PRESENTED" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reopened.StatusCode);

        var summary = await staff.GetFromJsonAsync<SummaryBody>(Url(applicationId));
        Assert.Equal("ACCEPTED", summary!.StatusCode);
        Assert.False(summary.Editable);
    }

    [Fact]
    public async Task A_repeated_id_in_the_payload_keeps_the_last_value_instead_of_failing()
    {
        // A double-clicked form used to abort the whole statement with a 500.
        var (staff, applicationId, _) = await SeedAsync();
        var competency = await AnyCompetencyAsync(applicationId);

        var response = await staff.PutAsJsonAsync($"{Url(applicationId)}/scores", new
        {
            scores = new[]
            {
                new { competencyId = competency, score = 2 },
                new { competencyId = competency, score = 5 }
            }
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var score = await QuerySingleAsync<short>(
            @"SELECT score FROM application_competency_score
               WHERE application_id = @applicationId AND competency_id = @competency",
            new { applicationId, competency });
        Assert.Equal(5, score);
    }

    [Fact]
    public async Task The_exam_range_guard_holds_in_the_database_on_its_own()
    {
        var (_, applicationId, _) = await SeedAsync();

        var code = await QuerySingleAsync<int?>(
            "SELECT code FROM fn_evaluation_save_exam(@applicationId, 150::smallint, 1)",
            new { applicationId });

        Assert.Equal(ErrorCode.BusinessRule, code);
    }

    [Fact]
    public async Task A_culture_question_from_another_vacancy_is_rejected()
    {
        var (staff, applicationId, _) = await SeedAsync(withCultureQuestions: true);
        var (_, otherApplication, _)  = await SeedAsync(withCultureQuestions: true);

        var foreign = await QuerySingleAsync<int>(
            @"SELECT q.id FROM vacancy_culture_question q
                JOIN application a ON a.vacancy_id = q.vacancy_id
               WHERE a.id = @otherApplication LIMIT 1", new { otherApplication });

        var response = await staff.PutAsJsonAsync($"{Url(applicationId)}/culture",
            new { answers = new[] { new { questionId = foreign, answerText = "x" } } });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/scores")]
    [InlineData("/answers")]
    [InlineData("/culture")]
    [InlineData("/interviews")]
    public async Task The_lists_answer_not_found_for_an_unknown_application(string path)
    {
        // They used to return 200 with an empty array for any id at all.
        var staff = await StaffClientAsync();

        var response = await staff.GetAsync($"{Url(999999)}{path}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Saving_the_same_interview_twice_changes_nothing()
    {
        var (staff, applicationId, _) = await SeedAsync();
        var jobId = await JobIdAsync(applicationId);
        var body  = new { successes = "Cumplió metas", realLeavingReason = "Salario" };

        await staff.PutAsJsonAsync($"{Url(applicationId)}/interviews/{jobId}", body);
        var again = await staff.PutAsJsonAsync($"{Url(applicationId)}/interviews/{jobId}", body);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);

        var rows = await QuerySingleAsync<int>(
            "SELECT count(*) FROM job_interview WHERE job_id = @jobId", new { jobId });
        Assert.Equal(1, rows);
    }

    [Fact]
    public async Task Every_write_leaves_a_trace()
    {
        var staffId = await SeedUserAsync(RoleCode.Recruiter);
        var staff   = _fixture.CreateClientFor(RoleCode.Recruiter, staffId);
        var applicationId = await SeedApplicationAsync(staff, submitted: true);

        await staff.PutAsJsonAsync($"{Url(applicationId)}/exam", new { examScore = 70 });

        var audited = await QuerySingleAsync<int>(
            @"SELECT count(*) FROM audit_event
               WHERE action = @action AND entity_id = @applicationId AND app_user_id = @staffId",
            new { action = AuditAction.ExamSaved, applicationId, staffId });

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

    // ---------------------------------------------------------------- a closed process

    /// <summary>
    /// La interfaz declara que un proceso cerrado queda sólo para consultar y hasta acá eso era
    /// una promesa del JSX: una petición directa escribía la evaluación igual. Va en
    /// `fn_evaluation_editable`, que es por donde pasan todas las escrituras.
    /// </summary>
    [Fact]
    public async Task Nothing_is_written_against_a_closed_vacancy()
    {
        var (staff, applicationId, vacancyId) = await SeedAsync();
        var competencyId = await AnyCompetencyAsync(applicationId);

        var close = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open",
            new { open = false, closeReasonId = (short)2 });   // 2 = Desierto, seeded in V019
        close.EnsureSuccessStatusCode();

        var scores = await staff.PutAsJsonAsync($"{Url(applicationId)}/scores",
            new { scores = new[] { new { competencyId, score = 4 } } });
        var exam = await staff.PutAsJsonAsync($"{Url(applicationId)}/exam", new { examScore = 80 });

        var problem = await scores.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.Equal(ErrorCode.VacancyClosed, problem!.ErrorCode);
        Assert.Equal(ErrorCode.VacancyClosed,
            (await exam.Content.ReadFromJsonAsync<ProblemBody>())!.ErrorCode);

        // Contra la tabla, no contra la función que se está probando.
        var stored = await QuerySingleAsync<long>(
            "SELECT count(*) FROM application_competency_score WHERE application_id = @applicationId",
            new { applicationId });
        Assert.Equal(0, stored);

        // Y al reabrir vuelve a escribirse: la guarda es sobre el estado, no un bloqueo permanente.
        await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/open", new { open = true });
        var reopened = await staff.PutAsJsonAsync($"{Url(applicationId)}/scores",
            new { scores = new[] { new { competencyId, score = 4 } } });
        Assert.True(reopened.IsSuccessStatusCode);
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
        Assert.Equal(HttpStatusCode.Created, client.StatusCode);
        var clientId = (await client.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        var templateId  = await QuerySingleAsync<short>(
            "SELECT id FROM position_template WHERE code = 'EXECUTIVE'");
        var recruiterId = await SeedUserAsync(RoleCode.Recruiter);

        var vacancy = await staff.PostAsJsonAsync("/api/vacancy", new
        {
            clientId, positionName = "Gerente", positionTemplateId = templateId, recruiterId,
            salaryMin = 5000m, salaryMax = 8000m
        });
        Assert.Equal(HttpStatusCode.Created, vacancy.StatusCode);
        var vacancyId = (await vacancy.Content.ReadFromJsonAsync<CreatedBody>())!.Id;

        if (withCultureQuestions)
        {
            var culture = await staff.PutAsJsonAsync($"/api/vacancy/{vacancyId}/culturequestions",
                new { questions = new[] { "¿Qué ambiente te funciona mejor?", "¿Qué valores no negocias?" } });
            Assert.Equal(HttpStatusCode.OK, culture.StatusCode);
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
            nationalId = NewValidDpi(),
            fullName = "Ana López", email = $"cand-{Guid.NewGuid():N}@example.com", vacancyId
        });
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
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
