-- R__fn_evaluation.sql
-- What the recruiter records after the CIDS interview: findings per job, competency scores,
-- answers, the exam mark and the final decision.
--
-- Named operations, not a CRUD with `option` — see the registered exception in ARQUITECTURA §4.
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload
--   40401  application, job or competency not found for this application
--   40903  the candidate has not submitted yet — there is nothing to evaluate
--   40904  the decision is closed; the evaluation is read-only
--   42201  business rule (score out of range, decision without a reason)
--   42202  the vacancy is closed; nothing is written against a closed process

-- ---------------------------------------------------------------- guard
-- Evaluation runs on a submitted form and stops once a decision is taken.
CREATE OR REPLACE FUNCTION fn_evaluation_editable(p_application_id integer)
RETURNS TABLE (vacancy_id integer, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_vacancy   integer;
    v_submitted timestamptz;
    v_status    varchar;
    v_status_id smallint;
BEGIN
    -- FOR NO KEY UPDATE serialises every evaluation write on this application. Without it two
    -- concurrent decisions both read an open status and both close the process: one accepts,
    -- the other rejects, and the first outcome is overwritten leaving two contradictory audit
    -- events. "No key" so it does not block the foreign keys pointing at this row.
    --
    -- The lock is taken on application alone, with no join. Under READ COMMITTED the loser of
    -- the race re-checks the plan against the updated row, and in a join it re-uses the status
    -- row it read before blocking: the winner has already moved status_id, the stale join no
    -- longer matches, and the caller gets 404 for an application that plainly exists. Reading
    -- the status in its own statement, after the lock, keeps the answer honest: 40904.
    SELECT a.vacancy_id, a.submitted_at, a.status_id INTO v_vacancy, v_submitted, v_status_id
      FROM application a
     WHERE a.id = p_application_id AND a.active
       FOR NO KEY UPDATE OF a;

    IF NOT FOUND THEN
        RETURN QUERY SELECT NULL::integer, 40401;
        RETURN;
    END IF;

    SELECT s.code INTO v_status FROM application_status s WHERE s.id = v_status_id;

    -- Two different refusals, two different codes: telling the recruiter "frozen" when the
    -- truth is "the candidate has not sent it yet" sends them looking in the wrong place.
    IF v_submitted IS NULL THEN
        RETURN QUERY SELECT NULL::integer, 40903;
        RETURN;
    END IF;

    IF v_status IN ('ACCEPTED', 'REJECTED') THEN
        RETURN QUERY SELECT NULL::integer, 40904;
        RETURN;
    END IF;

    -- A closed process takes no more work. Hiding the button was never the guard: the UI tells
    -- the recruiter a closed process is read-only, and until this check existed a direct request
    -- happily wrote an evaluation against it. Read in its own statement, after the lock and
    -- without joining it into the locking SELECT, for the reason spelled out above.
    IF NOT EXISTS (SELECT 1 FROM vacancy v WHERE v.id = v_vacancy AND v.open) THEN
        RETURN QUERY SELECT NULL::integer, 42202;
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

-- Existence on its own, so the list endpoints can answer 404 like the summary does instead of
-- an empty array for any id at all.
CREATE OR REPLACE FUNCTION fn_evaluation_exists(p_application_id integer)
RETURNS boolean
LANGUAGE sql
AS $$
    SELECT EXISTS (SELECT 1 FROM application a WHERE a.id = p_application_id AND a.active);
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

-- ---------------------------------------------------------------- Reference checks (TORC)
CREATE OR REPLACE FUNCTION fn_evaluation_reference_checks(p_application_id integer)
RETURNS TABLE (
    job_id                    integer,
    sort_order                smallint,
    company_name              varchar,
    position_name             varchar,
    start_date                date,
    end_date                  date,
    declared_supervisor_name  varchar,
    declared_supervisor_title varchar,
    declared_supervisor_phone varchar,
    declared_supervisor_email varchar,
    declared_rating_code      char,
    declared_rating_label     varchar,
    declared_rating_color_hex char,
    reference_check_id        integer,
    outcome_code              char,
    outcome_label             varchar,
    contacted_at              timestamptz,
    verified_rating_code      char,
    verified_rating_label     varchar,
    verified_rating_color_hex char,
    verified_position         varchar,
    verified_dates_match      boolean,
    notes                     text,
    rating_matches            boolean,
    discrepancy               boolean
)
LANGUAGE sql
AS $$
    SELECT j.id,
           j.sort_order,
           j.company_name,
           j.position_name,
           j.start_date,
           j.end_date,
           j.supervisor_name,
           j.supervisor_title,
           j.supervisor_phone,
           j.supervisor_email,
           j.supervisor_rating_code,
           dsr.label,
           dsr.color_hex,
           rc.id,
           COALESCE(rc.outcome_code, 'P'),
           COALESCE(ro.label, 'Pendiente'),
           rc.contacted_at,
           rc.verified_rating_code,
           vsr.label,
           vsr.color_hex,
           rc.verified_position,
           rc.verified_dates_match,
           rc.notes,
           CASE
               WHEN rc.outcome_code = 'C' AND rc.verified_rating_code IS NOT NULL
               THEN (j.supervisor_rating_code = rc.verified_rating_code)
               ELSE NULL
           END AS rating_matches,
           CASE
               WHEN rc.outcome_code = 'C' AND rc.verified_rating_code IS NOT NULL
               THEN (j.supervisor_rating_code <> rc.verified_rating_code)
               ELSE false
           END AS discrepancy
      FROM job j
      JOIN supervisor_rating dsr ON dsr.code = j.supervisor_rating_code
      LEFT JOIN reference_check rc ON rc.job_id = j.id
      LEFT JOIN reference_outcome ro ON ro.code = rc.outcome_code
      LEFT JOIN supervisor_rating vsr ON vsr.code = rc.verified_rating_code
     WHERE j.application_id = p_application_id
     ORDER BY j.start_date, j.sort_order;
$$;

CREATE OR REPLACE FUNCTION fn_evaluation_save_reference_check(
    p_application_id        integer,
    p_job_id                integer,
    p_outcome_code          char,
    p_contacted_at          timestamptz,
    p_verified_rating_code  char,
    p_verified_position     varchar,
    p_verified_dates_match  boolean,
    p_notes                 text,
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

    IF NOT EXISTS (SELECT 1 FROM job j
                    WHERE j.id = p_job_id AND j.application_id = p_application_id) THEN
        RETURN QUERY SELECT 'Job not found for this application.'::varchar, 40401;
        RETURN;
    END IF;

    IF p_outcome_code IS NULL OR NOT EXISTS (SELECT 1 FROM reference_outcome ro WHERE ro.code = p_outcome_code AND ro.active) THEN
        RETURN QUERY SELECT 'Invalid reference outcome.'::varchar, 40001;
        RETURN;
    END IF;

    IF p_verified_rating_code IS NOT NULL AND p_outcome_code <> 'C' THEN
        RETURN QUERY SELECT 'Verified rating is only allowed when reference was contacted.'::varchar, 40001;
        RETURN;
    END IF;

    IF p_verified_rating_code IS NOT NULL AND NOT EXISTS (SELECT 1 FROM supervisor_rating sr WHERE sr.code = p_verified_rating_code AND sr.active) THEN
        RETURN QUERY SELECT 'Invalid supervisor rating code.'::varchar, 40001;
        RETURN;
    END IF;

    INSERT INTO reference_check (job_id, outcome_code, contacted_at, verified_rating_code,
                                 verified_position, verified_dates_match, notes, created_by)
    VALUES (p_job_id, p_outcome_code, p_contacted_at, p_verified_rating_code,
            p_verified_position, p_verified_dates_match, p_notes, p_actor_id)
    ON CONFLICT (job_id) DO UPDATE
        SET outcome_code         = EXCLUDED.outcome_code,
            contacted_at         = EXCLUDED.contacted_at,
            verified_rating_code = EXCLUDED.verified_rating_code,
            verified_position    = EXCLUDED.verified_position,
            verified_dates_match = EXCLUDED.verified_dates_match,
            notes                = EXCLUDED.notes,
            updated_at           = now(),
            updated_by           = p_actor_id;

    RETURN QUERY SELECT 'Reference check saved.'::varchar, NULL::integer;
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
    -- Written as EXISTS rather than "SELECT the offender INTO a variable": a NULL id would
    -- leave that variable NULL and the guard would read as "nothing wrong".
    IF EXISTS (
        SELECT 1 FROM jsonb_to_recordset(COALESCE(p_scores, '[]'::jsonb))
                        AS x(competency_id smallint, score smallint)
         WHERE x.competency_id IS NULL
            OR NOT EXISTS (SELECT 1 FROM vacancy_competency vc
                            WHERE vc.vacancy_id = v_vacancy
                              AND vc.competency_id = x.competency_id))
    THEN
        RETURN QUERY SELECT 'That competency is not evaluated by this vacancy.'::varchar,
                            40401, NULL::bigint;
        RETURN;
    END IF;

    -- DISTINCT ON keeps the last occurrence of a repeated id. Without it a double-clicked
    -- form makes ON CONFLICT touch the same row twice and Postgres aborts the statement.
    INSERT INTO application_competency_score
        (application_id, vacancy_id, competency_id, score, created_by)
    SELECT DISTINCT ON (x.competency_id)
           p_application_id, v_vacancy, x.competency_id, x.score, p_actor_id
      FROM ROWS FROM (jsonb_to_recordset(COALESCE(p_scores, '[]'::jsonb))
                        AS (competency_id smallint, score smallint))
                WITH ORDINALITY AS x(competency_id, score, ord)
     ORDER BY x.competency_id, x.ord DESC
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

    -- Only active questions of competencies this vacancy evaluates. Without the active check
    -- an answer against a retired question saves fine and then never shows again — the
    -- recruiter's work disappears silently.
    IF EXISTS (
        SELECT 1 FROM jsonb_to_recordset(COALESCE(p_answers, '[]'::jsonb))
                        AS x(question_id smallint, answer_text text)
         WHERE x.question_id IS NULL
            OR NOT EXISTS (
                SELECT 1 FROM competency_question q
                  JOIN vacancy_competency vc ON vc.competency_id = q.competency_id
                  JOIN application a ON a.vacancy_id = vc.vacancy_id
                 WHERE q.id = x.question_id AND q.active AND a.id = p_application_id))
    THEN
        RETURN QUERY SELECT 'That question does not belong to this vacancy.'::varchar, 40401;
        RETURN;
    END IF;

    INSERT INTO application_competency_answer
        (application_id, competency_question_id, answer_text, created_by)
    SELECT DISTINCT ON (x.question_id)
           p_application_id, x.question_id, x.answer_text, p_actor_id
      FROM ROWS FROM (jsonb_to_recordset(COALESCE(p_answers, '[]'::jsonb))
                        AS (question_id smallint, answer_text text))
                WITH ORDINALITY AS x(question_id, answer_text, ord)
     WHERE COALESCE(btrim(x.answer_text), '') <> ''
     ORDER BY x.question_id, x.ord DESC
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

    IF EXISTS (
        SELECT 1 FROM jsonb_to_recordset(COALESCE(p_answers, '[]'::jsonb))
                        AS x(question_id integer, answer_text text)
         WHERE x.question_id IS NULL
            OR NOT EXISTS (SELECT 1 FROM vacancy_culture_question q
                            WHERE q.id = x.question_id AND q.vacancy_id = v_vacancy AND q.active))
    THEN
        RETURN QUERY SELECT 'That culture question does not belong to this vacancy.'::varchar, 40401;
        RETURN;
    END IF;

    INSERT INTO application_culture_answer
        (application_id, vacancy_id, vacancy_culture_question_id, answer_text, created_by)
    SELECT DISTINCT ON (x.question_id)
           p_application_id, v_vacancy, x.question_id, x.answer_text, p_actor_id
      FROM ROWS FROM (jsonb_to_recordset(COALESCE(p_answers, '[]'::jsonb))
                        AS (question_id integer, answer_text text))
                WITH ORDINALITY AS x(question_id, answer_text, ord)
     WHERE COALESCE(btrim(x.answer_text), '') <> ''
     ORDER BY x.question_id, x.ord DESC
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
     WHERE s.code = CASE WHEN p_accepted THEN 'ACCEPTED' ELSE 'REJECTED' END
       AND s.active;

    IF v_status IS NULL THEN
        RETURN QUERY SELECT 'The closing status is not configured.'::varchar, 40001;
        RETURN;
    END IF;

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

    -- The other path into a status change (fn_crud_application) leaves this trace; closing a
    -- process here must not be the one transition that goes unrecorded.
    PERFORM fn_audit_write(p_actor_id, 'APPLICATION_STATUS_CHANGED', 'application',
                           p_application_id, NULL, NULL,
                           jsonb_build_object('status',
                               CASE WHEN p_accepted THEN 'ACCEPTED' ELSE 'REJECTED' END));

    RETURN QUERY SELECT 'Decision recorded.'::varchar, NULL::integer;
END;
$$;
