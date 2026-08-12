-- R__fn_evaluation.sql
-- What the recruiter records after the CIDS interview: findings per job, competency scores,
-- answers, the exam mark and the final decision.
--
-- Named operations, not a CRUD with `option` — see the registered exception in ARQUITECTURA §4.
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload
--   40401  application, job or competency not found for this application
--   40902  the candidate has not submitted yet, or the decision is already closed
--   42201  business rule (score out of range, decision without a reason)

-- ---------------------------------------------------------------- guard
-- Evaluation runs on a submitted form and stops once a decision is taken. Both refusals are
-- state conflicts, so they share 40902: the recruiter is told the process moved on, not that
-- something is missing.
CREATE OR REPLACE FUNCTION fn_evaluation_editable(p_application_id integer)
RETURNS TABLE (vacancy_id integer, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_vacancy   integer;
    v_submitted timestamptz;
    v_status    varchar;
BEGIN
    SELECT a.vacancy_id, a.submitted_at, s.code INTO v_vacancy, v_submitted, v_status
      FROM application a
      JOIN application_status s ON s.id = a.status_id
     WHERE a.id = p_application_id AND a.active;

    IF NOT FOUND THEN
        RETURN QUERY SELECT NULL::integer, 40401;
        RETURN;
    END IF;

    IF v_submitted IS NULL THEN
        RETURN QUERY SELECT NULL::integer, 40902;
        RETURN;
    END IF;

    IF v_status IN ('ACCEPTED', 'REJECTED') THEN
        RETURN QUERY SELECT NULL::integer, 40902;
        RETURN;
    END IF;

    RETURN QUERY SELECT v_vacancy, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- the evaluation screen
-- Every competency the vacancy evaluates, with its score if already given. Competencies with
-- no score yet come back as NULL so the form renders the whole list and the recruiter sees
-- what is left, rather than a list that grows as they work.
CREATE OR REPLACE FUNCTION fn_evaluation_score_list(p_application_id integer)
RETURNS TABLE (
    competency_id  smallint,
    number         smallint,
    name           varchar,
    definition     text,
    category_name  varchar,
    score          smallint,
    question_count bigint
)
LANGUAGE sql
AS $$
    SELECT c.id, c.number, c.name, c.definition, cc.name, s.score,
           (SELECT count(*) FROM competency_question q
             WHERE q.competency_id = c.id AND q.active)
    FROM application a
    JOIN vacancy_competency vc ON vc.vacancy_id = a.vacancy_id
    JOIN competency c ON c.id = vc.competency_id
    JOIN competency_category cc ON cc.id = c.category_id
    LEFT JOIN application_competency_score s
           ON s.application_id = a.id AND s.competency_id = c.id
    WHERE a.id = p_application_id AND a.active
    ORDER BY c.number;
$$;

-- The question bank of this vacancy's competencies, with whatever the candidate answered.
CREATE OR REPLACE FUNCTION fn_evaluation_answer_list(p_application_id integer)
RETURNS TABLE (
    question_id   smallint,
    competency_id smallint,
    competency    varchar,
    question_text text,
    sort_order    smallint,
    answer_text   text
)
LANGUAGE sql
AS $$
    SELECT q.id, c.id, c.name, q.question_text, q.sort_order, ans.answer_text
    FROM application a
    JOIN vacancy_competency vc ON vc.vacancy_id = a.vacancy_id
    JOIN competency c ON c.id = vc.competency_id
    JOIN competency_question q ON q.competency_id = c.id AND q.active
    LEFT JOIN application_competency_answer ans
           ON ans.application_id = a.id AND ans.competency_question_id = q.id
    WHERE a.id = p_application_id AND a.active
    ORDER BY c.number, q.sort_order;
$$;

CREATE OR REPLACE FUNCTION fn_evaluation_culture_list(p_application_id integer)
RETURNS TABLE (
    question_id   integer,
    question_text text,
    sort_order    smallint,
    answer_text   text
)
LANGUAGE sql
AS $$
    SELECT q.id, q.question_text, q.sort_order, ans.answer_text
    FROM application a
    JOIN vacancy_culture_question q ON q.vacancy_id = a.vacancy_id AND q.active
    LEFT JOIN application_culture_answer ans
           ON ans.application_id = a.id AND ans.vacancy_culture_question_id = q.id
    WHERE a.id = p_application_id AND a.active
    ORDER BY q.sort_order;
$$;

-- Each job of the history with the CIDS findings recorded against it.
CREATE OR REPLACE FUNCTION fn_evaluation_interview_list(p_application_id integer)
RETURNS TABLE (
    job_id                integer,
    sort_order            smallint,
    company_name          varchar,
    position_name         varchar,
    supervisor_name       varchar,
    declared_reason_code  char,
    successes             text,
    failures              text,
    supervisor_strengths  text,
    supervisor_weaknesses text,
    overall_performance   text,
    real_leaving_reason   text
)
LANGUAGE sql
AS $$
    SELECT j.id, j.sort_order, j.company_name, j.position_name, j.supervisor_name,
           j.leaving_reason_code, i.successes, i.failures, i.supervisor_strengths,
           i.supervisor_weaknesses, i.overall_performance, i.real_leaving_reason
    FROM job j
    LEFT JOIN job_interview i ON i.job_id = j.id
    WHERE j.application_id = p_application_id
    ORDER BY j.sort_order;
$$;

-- Headline numbers. The average is a guide, never a verdict: the platform does not label
-- anyone A/B/C, and this is deliberately the only aggregate it computes.
CREATE OR REPLACE FUNCTION fn_evaluation_summary(p_application_id integer)
RETURNS TABLE (
    competency_total  bigint,
    competency_scored bigint,
    competency_average numeric,
    exam_score        smallint,
    decision_reason   text,
    decided_at        timestamptz,
    decided_by_name   varchar,
    status_code       varchar,
    editable          boolean
)
LANGUAGE sql
AS $$
    SELECT (SELECT count(*) FROM vacancy_competency vc WHERE vc.vacancy_id = a.vacancy_id),
           (SELECT count(*) FROM application_competency_score s WHERE s.application_id = a.id),
           (SELECT round(avg(s.score), 2) FROM application_competency_score s
             WHERE s.application_id = a.id),
           e.exam_score, e.decision_reason, e.decided_at, u.full_name, st.code,
           (a.submitted_at IS NOT NULL AND st.code NOT IN ('ACCEPTED', 'REJECTED'))
    FROM application a
    JOIN application_status st ON st.id = a.status_id
    LEFT JOIN application_evaluation e ON e.application_id = a.id
    LEFT JOIN app_user u ON u.id = e.decided_by
    WHERE a.id = p_application_id AND a.active;
$$;

-- ---------------------------------------------------------------- CIDS per job
CREATE OR REPLACE FUNCTION fn_evaluation_save_interview(
    p_application_id        integer,
    p_job_id                integer,
    p_successes             text,
    p_failures              text,
    p_supervisor_strengths  text,
    p_supervisor_weaknesses text,
    p_overall_performance   text,
    p_real_leaving_reason   text,
    p_actor_id              integer
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_code integer;
BEGIN
    SELECT g.code INTO v_code FROM fn_evaluation_editable(p_application_id) g;

    IF v_code IS NOT NULL THEN
        RETURN QUERY SELECT 'Cannot evaluate that application.'::varchar, v_code;
        RETURN;
    END IF;

    -- The job must belong to this application: otherwise a mistyped id would file findings
    -- about one candidate's employer under another candidate's interview.
    IF NOT EXISTS (SELECT 1 FROM job j
                    WHERE j.id = p_job_id AND j.application_id = p_application_id) THEN
        RETURN QUERY SELECT 'Job not found for this application.'::varchar, 40401;
        RETURN;
    END IF;

    INSERT INTO job_interview (job_id, successes, failures, supervisor_strengths,
                               supervisor_weaknesses, overall_performance, real_leaving_reason,
                               created_by)
    VALUES (p_job_id, p_successes, p_failures, p_supervisor_strengths, p_supervisor_weaknesses,
            p_overall_performance, p_real_leaving_reason, p_actor_id)
    ON CONFLICT (job_id) DO UPDATE
        SET successes             = EXCLUDED.successes,
            failures              = EXCLUDED.failures,
            supervisor_strengths  = EXCLUDED.supervisor_strengths,
            supervisor_weaknesses = EXCLUDED.supervisor_weaknesses,
            overall_performance   = EXCLUDED.overall_performance,
            real_leaving_reason   = EXCLUDED.real_leaving_reason,
            updated_at            = now(),
            updated_by            = p_actor_id;

    RETURN QUERY SELECT 'Interview saved.'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- scores
-- Upsert per competency rather than wipe-and-refill: replacing the whole set would delete rows
-- the new payload keeps and trip the composite foreign key mid-statement, and it makes a
-- repeated save genuinely idempotent.
CREATE OR REPLACE FUNCTION fn_evaluation_set_scores(
    p_application_id integer,
    p_scores         jsonb,
    p_actor_id       integer
)
RETURNS TABLE (message varchar, code integer, scored bigint)
LANGUAGE plpgsql
AS $$
DECLARE
    v_code    integer;
    v_vacancy integer;
    v_bad     smallint;
BEGIN
    SELECT g.vacancy_id, g.code INTO v_vacancy, v_code
      FROM fn_evaluation_editable(p_application_id) g;

    IF v_code IS NOT NULL THEN
        RETURN QUERY SELECT 'Cannot evaluate that application.'::varchar, v_code, NULL::bigint;
        RETURN;
    END IF;

    IF EXISTS (SELECT 1 FROM jsonb_to_recordset(COALESCE(p_scores, '[]'::jsonb))
                         AS x(competency_id smallint, score smallint)
                WHERE x.score IS NULL OR x.score < 1 OR x.score > 5) THEN
        RETURN QUERY SELECT 'Scores run from 1 to 5.'::varchar, 42201, NULL::bigint;
        RETURN;
    END IF;

    -- A competency the vacancy does not evaluate has no place here. The composite FK would
    -- reject it anyway, but as a raw constraint violation instead of a readable answer.
    SELECT x.competency_id INTO v_bad
      FROM jsonb_to_recordset(COALESCE(p_scores, '[]'::jsonb))
             AS x(competency_id smallint, score smallint)
     WHERE NOT EXISTS (SELECT 1 FROM vacancy_competency vc
                        WHERE vc.vacancy_id = v_vacancy AND vc.competency_id = x.competency_id)
     LIMIT 1;

    IF v_bad IS NOT NULL THEN
        RETURN QUERY SELECT 'That competency is not evaluated by this vacancy.'::varchar,
                            40401, NULL::bigint;
        RETURN;
    END IF;

    INSERT INTO application_competency_score
        (application_id, vacancy_id, competency_id, score, created_by)
    SELECT p_application_id, v_vacancy, x.competency_id, x.score, p_actor_id
      FROM jsonb_to_recordset(COALESCE(p_scores, '[]'::jsonb))
             AS x(competency_id smallint, score smallint)
    ON CONFLICT (application_id, competency_id) DO UPDATE
        SET score = EXCLUDED.score, updated_at = now(), updated_by = p_actor_id;

    RETURN QUERY SELECT 'Scores saved.'::varchar, NULL::integer,
        (SELECT count(*) FROM application_competency_score s WHERE s.application_id = p_application_id);
END;
$$;

-- ---------------------------------------------------------------- answers
CREATE OR REPLACE FUNCTION fn_evaluation_set_answers(
    p_application_id integer,
    p_answers        jsonb,
    p_actor_id       integer
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_code integer;
    v_bad  smallint;
BEGIN
    SELECT g.code INTO v_code FROM fn_evaluation_editable(p_application_id) g;

    IF v_code IS NOT NULL THEN
        RETURN QUERY SELECT 'Cannot evaluate that application.'::varchar, v_code;
        RETURN;
    END IF;

    -- Only questions belonging to competencies this vacancy evaluates.
    SELECT x.question_id INTO v_bad
      FROM jsonb_to_recordset(COALESCE(p_answers, '[]'::jsonb))
             AS x(question_id smallint, answer_text text)
     WHERE NOT EXISTS (
        SELECT 1 FROM competency_question q
          JOIN vacancy_competency vc ON vc.competency_id = q.competency_id
          JOIN application a ON a.vacancy_id = vc.vacancy_id
         WHERE q.id = x.question_id AND a.id = p_application_id)
     LIMIT 1;

    IF v_bad IS NOT NULL THEN
        RETURN QUERY SELECT 'That question does not belong to this vacancy.'::varchar, 40401;
        RETURN;
    END IF;

    INSERT INTO application_competency_answer
        (application_id, competency_question_id, answer_text, created_by)
    SELECT p_application_id, x.question_id, x.answer_text, p_actor_id
      FROM jsonb_to_recordset(COALESCE(p_answers, '[]'::jsonb))
             AS x(question_id smallint, answer_text text)
     WHERE COALESCE(btrim(x.answer_text), '') <> ''
    ON CONFLICT (application_id, competency_question_id) DO UPDATE
        SET answer_text = EXCLUDED.answer_text, updated_at = now(), updated_by = p_actor_id;

    RETURN QUERY SELECT 'Answers saved.'::varchar, NULL::integer;
END;
$$;

CREATE OR REPLACE FUNCTION fn_evaluation_set_culture_answers(
    p_application_id integer,
    p_answers        jsonb,
    p_actor_id       integer
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_code    integer;
    v_vacancy integer;
    v_bad     integer;
BEGIN
    SELECT g.vacancy_id, g.code INTO v_vacancy, v_code
      FROM fn_evaluation_editable(p_application_id) g;

    IF v_code IS NOT NULL THEN
        RETURN QUERY SELECT 'Cannot evaluate that application.'::varchar, v_code;
        RETURN;
    END IF;

    SELECT x.question_id INTO v_bad
      FROM jsonb_to_recordset(COALESCE(p_answers, '[]'::jsonb))
             AS x(question_id integer, answer_text text)
     WHERE NOT EXISTS (SELECT 1 FROM vacancy_culture_question q
                        WHERE q.id = x.question_id AND q.vacancy_id = v_vacancy AND q.active)
     LIMIT 1;

    IF v_bad IS NOT NULL THEN
        RETURN QUERY SELECT 'That culture question does not belong to this vacancy.'::varchar, 40401;
        RETURN;
    END IF;

    INSERT INTO application_culture_answer
        (application_id, vacancy_id, vacancy_culture_question_id, answer_text, created_by)
    SELECT p_application_id, v_vacancy, x.question_id, x.answer_text, p_actor_id
      FROM jsonb_to_recordset(COALESCE(p_answers, '[]'::jsonb))
             AS x(question_id integer, answer_text text)
     WHERE COALESCE(btrim(x.answer_text), '') <> ''
    ON CONFLICT (application_id, vacancy_culture_question_id) DO UPDATE
        SET answer_text = EXCLUDED.answer_text, updated_at = now(), updated_by = p_actor_id;

    RETURN QUERY SELECT 'Culture answers saved.'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- exam mark
CREATE OR REPLACE FUNCTION fn_evaluation_save_exam(
    p_application_id integer,
    p_exam_score     smallint,
    p_actor_id       integer
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_code integer;
BEGIN
    SELECT g.code INTO v_code FROM fn_evaluation_editable(p_application_id) g;

    IF v_code IS NOT NULL THEN
        RETURN QUERY SELECT 'Cannot evaluate that application.'::varchar, v_code;
        RETURN;
    END IF;

    IF p_exam_score IS NOT NULL AND (p_exam_score < 0 OR p_exam_score > 100) THEN
        RETURN QUERY SELECT 'The exam mark runs from 0 to 100.'::varchar, 42201;
        RETURN;
    END IF;

    INSERT INTO application_evaluation (application_id, exam_score, created_by)
    VALUES (p_application_id, p_exam_score, p_actor_id)
    ON CONFLICT (application_id) DO UPDATE
        SET exam_score = EXCLUDED.exam_score, updated_at = now(), updated_by = p_actor_id;

    RETURN QUERY SELECT 'Exam mark saved.'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- final decision
-- Closing the process. The reason is mandatory: the platform never labels anyone A/B/C, so the
-- written judgement is the only record of why this person was accepted or turned down.
CREATE OR REPLACE FUNCTION fn_evaluation_decide(
    p_application_id integer,
    p_accepted       boolean,
    p_reason         text,
    p_actor_id       integer
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_code    integer;
    v_status  smallint;
BEGIN
    SELECT g.code INTO v_code FROM fn_evaluation_editable(p_application_id) g;

    IF v_code IS NOT NULL THEN
        RETURN QUERY SELECT 'Cannot evaluate that application.'::varchar, v_code;
        RETURN;
    END IF;

    IF p_reason IS NULL OR btrim(p_reason) = '' THEN
        RETURN QUERY SELECT 'A written reason is required to close the process.'::varchar, 42201;
        RETURN;
    END IF;

    SELECT s.id INTO v_status FROM application_status s
     WHERE s.code = CASE WHEN p_accepted THEN 'ACCEPTED' ELSE 'REJECTED' END;

    INSERT INTO application_evaluation
        (application_id, decision_reason, decided_at, decided_by, created_by)
    VALUES (p_application_id, btrim(p_reason), now(), p_actor_id, p_actor_id)
    ON CONFLICT (application_id) DO UPDATE
        SET decision_reason = EXCLUDED.decision_reason,
            decided_at      = EXCLUDED.decided_at,
            decided_by      = EXCLUDED.decided_by,
            updated_at      = now(),
            updated_by      = p_actor_id;

    UPDATE application a
       SET status_id = v_status, updated_at = now(), updated_by = p_actor_id
     WHERE a.id = p_application_id;

    RETURN QUERY SELECT 'Decision recorded.'::varchar, NULL::integer;
END;
$$;
