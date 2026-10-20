-- R__fn_candidate_form.sql
-- The candidate's self-service questionnaire: education, professional history, salary expectation,
-- terms acceptance, and submission.
--
-- All functions take both application_id and candidate_id: the caller's identity is always
-- checked against the application, so one candidate can never read or write another's process.
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload (missing required field, invalid date range, etc.)
--   40002  invalid date logic (end before start, future dates, still-employed mismatch)
--   40401  application not found or not owned by candidate
--   40902  application already submitted (write refused)
--   42201  business rule failed (incomplete TORC supervisor details; cannot submit with
--          missing required sections)
--   42204  the job's dates overlap another job already in the history
--
-- A closed vacancy is NOT a distinct code: it answers 40401, so the candidate cannot probe it.

-- ---------------------------------------------------------------- application writability
-- The single gate used by every save endpoint. Returns (application_id, code):
--   (id, NULL)   -> allowed
--   (NULL, code) -> refused, with the specific error code
CREATE OR REPLACE FUNCTION fn_form_writable_application(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (application_id integer, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_submitted timestamptz;
    v_vacancy   integer;
    v_open      boolean;
BEGIN
    -- FOR NO KEY UPDATE serialises every write path on this application, not just the submit.
    -- Without it a save and a submit racing each other both read submitted_at as NULL: the
    -- submit freezes the file, the save lands after it, and the expedient no longer matches
    -- what was declared sent. The lock is what makes "submitted means frozen" true.
    --
    -- The locking statement carries NO JOIN, deliberately. Under READ COMMITTED the loser
    -- re-evaluates its plan against the updated row but reuses the rows it already read from
    -- the other side of a join, so joining `vacancy` here reports "not found" for an
    -- application that exists. Lock first, read the vacancy in a separate statement.
    SELECT a.submitted_at, a.vacancy_id INTO v_submitted, v_vacancy
      FROM application a
     WHERE a.id = p_application_id
       AND a.candidate_id = p_candidate_id
       AND a.active
       FOR NO KEY UPDATE;

    IF NOT FOUND THEN
        RETURN QUERY SELECT NULL::integer, 40401;   -- not found or not owned
        RETURN;
    END IF;

    SELECT v.active AND v.open INTO v_open
      FROM vacancy v
     WHERE v.id = v_vacancy;

    -- Checked before the submitted_at branch: a closed vacancy is not a state the candidate
    -- should be able to probe, so it looks absent rather than answering about the file.
    IF NOT COALESCE(v_open, false) THEN
        RETURN QUERY SELECT NULL::integer, 40401;
        RETURN;
    END IF;

    IF v_submitted IS NOT NULL THEN
        RETURN QUERY SELECT NULL::integer, 40902;   -- already submitted
        RETURN;
    END IF;

    RETURN QUERY SELECT p_application_id, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- review and reads
-- Renamed from fn_form_applications. The old name has to be dropped explicitly: a repeatable
-- migration only ever creates the new one, so on any already-migrated database the previous
-- function would survive as callable dead surface that nobody maintains.
DROP FUNCTION IF EXISTS fn_form_applications(integer);

CREATE OR REPLACE FUNCTION fn_form_my_applications(p_candidate_id integer)
RETURNS TABLE (
    application_id integer,
    vacancy_id     integer,
    position_name  varchar,
    client_name    varchar,
    status_code    varchar,
    submitted_at   timestamptz,
    writable       boolean
)
LANGUAGE sql
AS $$
    SELECT a.id, a.vacancy_id, v.position_name, c.name, s.code, a.submitted_at,
           (a.submitted_at IS NULL AND v.active AND v.open)
    FROM application a
    JOIN vacancy v ON v.id = a.vacancy_id
    JOIN client c ON c.id = v.client_id
    JOIN application_status s ON s.id = a.status_id
    WHERE a.candidate_id = p_candidate_id AND a.active
    ORDER BY a.created_at DESC;
$$;

DROP FUNCTION IF EXISTS fn_form_education_list(integer, integer);

CREATE OR REPLACE FUNCTION fn_form_education_list(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (
    id                  integer,
    education_level_id  smallint,
    level_name          varchar,
    required            boolean,
    university_id       smallint,
    university_name     varchar,
    institution         varchar,
    program_name        varchar,
    education_status_id smallint,
    status_name         varchar,
    needs_term          boolean,
    term_regime         char(1),
    term_number         smallint
)
LANGUAGE sql
AS $$
    -- Every level is returned, filled or not, so the wizard renders the whole section and the
    -- candidate can see what is still missing.
    SELECT e.id, el.id, el.name, el.required,
           e.university_id, u.name, e.institution, e.program_name,
           e.education_status_id, es.name, es.needs_term,
           e.term_regime, e.term_number
    FROM education_level el
    LEFT JOIN education e
           ON e.education_level_id = el.id
          AND e.application_id = p_application_id
    LEFT JOIN university u ON u.id = e.university_id
    LEFT JOIN education_status es ON es.id = e.education_status_id
    WHERE el.active
      AND EXISTS (SELECT 1 FROM application a
                   WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active)
    ORDER BY el.sort_order;
$$;

CREATE OR REPLACE FUNCTION fn_form_job_list(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (
    id                     integer,
    sort_order             smallint,
    company_name           varchar,
    position_name          varchar,
    start_date             date,
    end_date               date,
    monthly_salary         numeric,
    leaving_reason_code    char,
    supervisor_rating_code char,
    supervisor_name        varchar,
    supervisor_title       varchar,
    supervisor_phone       varchar,
    supervisor_email       varchar
)
LANGUAGE sql
AS $$
    SELECT j.id, j.sort_order, j.company_name, j.position_name, j.start_date, j.end_date,
           j.monthly_salary, j.leaving_reason_code, j.supervisor_rating_code,
           j.supervisor_name, j.supervisor_title, j.supervisor_phone, j.supervisor_email
    FROM job j
    WHERE j.application_id = p_application_id
      AND EXISTS (SELECT 1 FROM application a
                   WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active)
    ORDER BY j.sort_order;
$$;

-- ---------------------------------------------------------------- page saves
-- Upsert by level: the wizard saves the whole education page on every step forward, and the
-- candidate may go back and correct it any number of times before submitting.
DROP FUNCTION IF EXISTS fn_form_save_education(integer, integer, smallint, varchar, varchar, varchar);
DROP FUNCTION IF EXISTS fn_form_save_education(integer, integer, smallint, smallint, varchar, varchar, smallint, char, smallint);

CREATE OR REPLACE FUNCTION fn_form_save_education(
    p_application_id      integer,
    p_candidate_id        integer,
    p_education_level_id  smallint,
    p_university_id       smallint DEFAULT NULL,
    p_institution         varchar  DEFAULT NULL,
    p_program_name        varchar  DEFAULT NULL,
    p_education_status_id smallint DEFAULT NULL,
    p_term_regime         char(1)  DEFAULT NULL,
    p_term_number         smallint DEFAULT NULL
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_app        integer;
    v_code       integer;
    v_level_name varchar;
    v_needs_term boolean;
BEGIN
    -- Checked on the identifier, not on the absence of a code: a guard that returned no row at
    -- all would leave v_code NULL and read as "allowed".
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401);
        RETURN;
    END IF;

    SELECT el.name INTO v_level_name
      FROM education_level el
     WHERE el.id = p_education_level_id AND el.active;

    IF v_level_name IS NULL THEN
        RETURN QUERY SELECT 'Unknown education level.'::varchar, 40001;
        RETURN;
    END IF;

    IF p_program_name IS NULL OR btrim(p_program_name) = '' THEN
        RETURN QUERY SELECT 'Programme name is required.'::varchar, 40001;
        RETURN;
    END IF;

    -- Institution / University rules:
    IF v_level_name = 'Diversificado' THEN
        IF p_university_id IS NOT NULL THEN
            RETURN QUERY SELECT 'Diversificado cannot have a university.'::varchar, 40001;
            RETURN;
        END IF;
        IF p_institution IS NULL OR btrim(p_institution) = '' THEN
            RETURN QUERY SELECT 'Institution is required for Diversificado.'::varchar, 40001;
            RETURN;
        END IF;
    ELSE
        -- Higher education (Licenciatura, Maestría, etc.): exactly one of university_id or custom institution
        IF p_university_id IS NOT NULL AND (p_institution IS NOT NULL AND btrim(p_institution) <> '') THEN
            RETURN QUERY SELECT 'Provide either a university from the list or a custom institution name, not both.'::varchar, 40001;
            RETURN;
        END IF;
        IF p_university_id IS NULL AND (p_institution IS NULL OR btrim(p_institution) = '') THEN
            RETURN QUERY SELECT 'Institution or university is required.'::varchar, 40001;
            RETURN;
        END IF;
        IF p_university_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM university u WHERE u.id = p_university_id AND u.active) THEN
            RETURN QUERY SELECT 'Unknown or inactive university.'::varchar, 40001;
            RETURN;
        END IF;
    END IF;

    -- Status & Term progress validation (optional in drafts, but if provided, must be coherent)
    IF p_education_status_id IS NOT NULL THEN
        SELECT es.needs_term INTO v_needs_term
          FROM education_level_status els
          JOIN education_status es ON es.id = els.education_status_id
         WHERE els.education_level_id = p_education_level_id
           AND els.education_status_id = p_education_status_id
           AND es.active;

        IF v_needs_term IS NULL THEN
            RETURN QUERY SELECT 'Status is not valid for this education level.'::varchar, 40001;
            RETURN;
        END IF;

        IF v_needs_term THEN
            IF p_term_regime IS NOT NULL OR p_term_number IS NOT NULL THEN
                IF p_term_regime IS NULL OR p_term_number IS NULL THEN
                    RETURN QUERY SELECT 'Both term regime and term number are required.'::varchar, 40001;
                    RETURN;
                END IF;
                IF p_term_regime NOT IN ('S', 'T') THEN
                    RETURN QUERY SELECT 'Term regime must be S (semester) or T (trimester).'::varchar, 40001;
                    RETURN;
                END IF;
                IF p_term_regime = 'S' AND (p_term_number < 1 OR p_term_number > 10) THEN
                    RETURN QUERY SELECT 'Semester must be between 1 and 10.'::varchar, 40001;
                    RETURN;
                END IF;
                -- A trimester is 4 per year, so five years of study is 20 — not 15.
                IF p_term_regime = 'T' AND (p_term_number < 1 OR p_term_number > 20) THEN
                    RETURN QUERY SELECT 'Trimester must be between 1 and 20.'::varchar, 40001;
                    RETURN;
                END IF;
            END IF;
        ELSE
            IF p_term_regime IS NOT NULL OR p_term_number IS NOT NULL THEN
                RETURN QUERY SELECT 'Term regime and number must be omitted for this status.'::varchar, 40001;
                RETURN;
            END IF;
        END IF;
    ELSE
        IF p_term_regime IS NOT NULL OR p_term_number IS NOT NULL THEN
            RETURN QUERY SELECT 'Term cannot be set without an education status.'::varchar, 40001;
            RETURN;
        END IF;
    END IF;

    INSERT INTO education (
        application_id, education_level_id, university_id, institution,
        program_name, education_status_id, term_regime, term_number, updated_at
    )
    VALUES (
        p_application_id, p_education_level_id, p_university_id,
        NULLIF(btrim(p_institution), ''), btrim(p_program_name),
        p_education_status_id, p_term_regime, p_term_number, now()
    )
    ON CONFLICT (application_id, education_level_id) DO UPDATE
        SET university_id       = EXCLUDED.university_id,
            institution         = EXCLUDED.institution,
            program_name        = EXCLUDED.program_name,
            education_status_id = EXCLUDED.education_status_id,
            term_regime         = EXCLUDED.term_regime,
            term_number         = EXCLUDED.term_number,
            updated_at          = now();

    RETURN QUERY SELECT 'Saved.'::varchar, NULL::integer;
END;
$$;

-- Removing a level the candidate filled in by mistake (an optional degree, say).
CREATE OR REPLACE FUNCTION fn_form_clear_education(
    p_application_id     integer,
    p_candidate_id       integer,
    p_education_level_id smallint
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_app  integer;
    v_code integer;
BEGIN
    -- Checked on the identifier, not on the absence of a code: a guard that returned no row at
    -- all would leave v_code NULL and read as "allowed".
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401);
        RETURN;
    END IF;

    DELETE FROM education
     WHERE application_id = p_application_id AND education_level_id = p_education_level_id;

    RETURN QUERY SELECT 'Cleared.'::varchar, NULL::integer;
END;
$$;

-- The overlap rule, in one place: fn_form_save_job and fn_form_blockers both call it, so a save
-- and a submit can never disagree about what counts as two jobs at once. The wizard mirrors it in
-- lib/validation/jobOverlap.ts.
--
--   * Month precision, like the form. Every date goes through date_trunc, stored ones too: rows
--     saved before the dates were normalised can carry a day other than the 1st.
--   * Half-open: two jobs overlap when each starts before the other ends, so leaving in June and
--     starting the next job in June is allowed, it is how people change employers.
--   * A job still held runs through the current month: its end is the 1st of next month. Day
--     precision (today) would let a job started this month slip past an open one on the 1st.
--   * "Today" is Guatemala's, like the reporting view and the candidate's own phone. The server
--     clock is UTC, six hours ahead: on the evening of the last day of a month it already reads
--     the next one, and the save would disagree with the wizard.
--
-- p_today exists for the tests: the rule can be checked on the 1st and on the last day of a month
-- without waiting for the calendar.
DROP FUNCTION IF EXISTS fn_form_open_job_end();

DROP FUNCTION IF EXISTS fn_form_business_today();

CREATE OR REPLACE FUNCTION fn_form_business_today(p_now timestamptz DEFAULT now())
RETURNS date
LANGUAGE sql
STABLE
AS $$
    SELECT (p_now AT TIME ZONE 'America/Guatemala')::date;
$$;

CREATE OR REPLACE FUNCTION fn_form_jobs_overlap(
    p_a_start date,
    p_a_end   date,
    p_b_start date,
    p_b_end   date,
    p_today   date DEFAULT fn_form_business_today()
)
RETURNS boolean
LANGUAGE sql
STABLE
AS $$
    SELECT date_trunc('month', p_a_start)
             < COALESCE(date_trunc('month', p_b_end), date_trunc('month', p_today) + interval '1 month')
       AND date_trunc('month', p_b_start)
             < COALESCE(date_trunc('month', p_a_end), date_trunc('month', p_today) + interval '1 month');
$$;

-- One job page. Dates are validated here and not only at submit, so the candidate is corrected
-- while the page is in front of them rather than five pages later.
CREATE OR REPLACE FUNCTION fn_form_save_job(
    p_application_id         integer,
    p_candidate_id           integer,
    p_sort_order             smallint,
    p_company_name           varchar,
    p_position_name          varchar,
    p_start_date             date,
    p_end_date               date,
    p_monthly_salary         numeric,
    p_leaving_reason_code    char(1),
    p_supervisor_rating_code char(1),
    p_supervisor_name        varchar,
    p_supervisor_title       varchar,
    p_supervisor_phone       varchar,
    p_supervisor_email       varchar
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_app  integer;
    v_code integer;
    v_other smallint;
BEGIN
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401);
        RETURN;
    END IF;

    IF p_sort_order NOT BETWEEN 1 AND 5 THEN
        RETURN QUERY SELECT 'A history holds at most five jobs.'::varchar, 40001;
        RETURN;
    END IF;

    -- The four NOT NULL columns are checked here too, not just in the DTO: without them a null
    -- slips past the date and leaving-reason guards below (NULL comparisons are never true),
    -- reaches the INSERT, and comes back as a constraint violation — a 500 where the caller
    -- should have received 40001.
    IF p_company_name IS NULL OR btrim(p_company_name) = ''
       OR p_position_name IS NULL OR btrim(p_position_name) = ''
       OR p_start_date IS NULL OR p_monthly_salary IS NULL
       OR p_leaving_reason_code IS NULL OR p_supervisor_rating_code IS NULL THEN
        RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001;
        RETURN;
    END IF;

    -- TORC: the candidate is told up front that these people will be called. Without a name,
    -- a title and a way to reach them the whole method stops working, so it blocks the save.
    IF p_supervisor_name IS NULL OR btrim(p_supervisor_name) = ''
       OR p_supervisor_title IS NULL OR btrim(p_supervisor_title) = ''
       OR (COALESCE(btrim(p_supervisor_phone), '') = ''
           AND COALESCE(btrim(p_supervisor_email), '') = '') THEN
        RETURN QUERY SELECT
            'Every job needs the supervisor''s name, title and a way to reach them.'::varchar,
            42201;
        RETURN;
    END IF;

    IF p_start_date > CURRENT_DATE OR (p_end_date IS NOT NULL AND p_end_date > CURRENT_DATE) THEN
        RETURN QUERY SELECT 'Dates cannot be in the future.'::varchar, 40002;
        RETURN;
    END IF;

    IF p_end_date IS NOT NULL AND p_end_date < p_start_date THEN
        RETURN QUERY SELECT 'The end date cannot precede the start date.'::varchar, 40002;
        RETURN;
    END IF;

    -- "Still employed" is the absence of an end date, not a separate flag (3NF); the CHECK on
    -- the table enforces the pair, this turns it into a readable message.
    IF (p_leaving_reason_code = 'N') <> (p_end_date IS NULL) THEN
        RETURN QUERY SELECT
            'A job still held has no end date, and a job that ended needs one.'::varchar, 40002;
        RETURN;
    END IF;

    -- The form captures month and year, so dates are normalised to the first of the month.
    -- Otherwise the gap rule compares day-precision dates with month arithmetic and misfires
    -- both ways: 30 real days can read as two months, 58 days as one.
    p_start_date := date_trunc('month', p_start_date)::date;
    p_end_date   := date_trunc('month', p_end_date)::date;

    -- Two jobs at the same time are refused (the owner's rule: nobody holds two jobs in the same
    -- dates; see fn_form_jobs_overlap). The slot being saved is excluded, so correcting a job is
    -- never compared with its own previous version.
    --
    -- Nor is a job whose dates did not change. A history saved before the rule can hold an old
    -- pair, and the wizard only leaves a job page through "save and continue": checking an
    -- untouched job 1 against a bad job 2 refused job 1 and the candidate never reached job 2 to
    -- fix it. The pending item in fn_form_blockers still stops the submit until one is corrected.
    --
    -- The application row is locked by fn_form_writable_application, so two tabs saving
    -- different slots cannot both pass this check.
    SELECT j.sort_order INTO v_other
      FROM job j
     WHERE j.application_id = p_application_id
       AND j.sort_order <> p_sort_order
       AND fn_form_jobs_overlap(p_start_date, p_end_date, j.start_date, j.end_date)
       AND NOT EXISTS (SELECT 1 FROM job same
                        WHERE same.application_id = p_application_id
                          AND same.sort_order = p_sort_order
                          AND date_trunc('month', same.start_date) = p_start_date
                          AND date_trunc('month', same.end_date) IS NOT DISTINCT FROM p_end_date)
     ORDER BY j.sort_order
     LIMIT 1;

    IF v_other IS NOT NULL THEN
        RETURN QUERY SELECT format('Those dates overlap job %s.', v_other)::varchar, 42204;
        RETURN;
    END IF;

    INSERT INTO job (application_id, sort_order, company_name, position_name, start_date, end_date,
                     monthly_salary, leaving_reason_code, supervisor_rating_code,
                     supervisor_name, supervisor_title, supervisor_phone, supervisor_email)
    VALUES (p_application_id, p_sort_order, btrim(p_company_name), btrim(p_position_name),
            p_start_date, p_end_date, p_monthly_salary, p_leaving_reason_code,
            p_supervisor_rating_code, btrim(p_supervisor_name), btrim(p_supervisor_title),
            NULLIF(btrim(COALESCE(p_supervisor_phone, '')), ''),
            NULLIF(btrim(COALESCE(p_supervisor_email, '')), ''))
    ON CONFLICT (application_id, sort_order) DO UPDATE
        SET company_name           = EXCLUDED.company_name,
            position_name          = EXCLUDED.position_name,
            start_date             = EXCLUDED.start_date,
            end_date               = EXCLUDED.end_date,
            monthly_salary         = EXCLUDED.monthly_salary,
            leaving_reason_code    = EXCLUDED.leaving_reason_code,
            supervisor_rating_code = EXCLUDED.supervisor_rating_code,
            supervisor_name        = EXCLUDED.supervisor_name,
            supervisor_title       = EXCLUDED.supervisor_title,
            supervisor_phone       = EXCLUDED.supervisor_phone,
            supervisor_email       = EXCLUDED.supervisor_email,
            updated_at             = now();

    RETURN QUERY SELECT 'Saved.'::varchar, NULL::integer;
END;
$$;

CREATE OR REPLACE FUNCTION fn_form_delete_job(
    p_application_id integer,
    p_candidate_id   integer,
    p_sort_order     smallint
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_app  integer;
    v_code integer;
BEGIN
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401);
        RETURN;
    END IF;

    DELETE FROM job WHERE application_id = p_application_id AND sort_order = p_sort_order;

    RETURN QUERY SELECT 'Deleted.'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- terms and conditions
CREATE OR REPLACE FUNCTION fn_form_get_current_terms()
RETURNS TABLE (
    id           smallint,
    version      varchar,
    title        varchar,
    body         text,
    published_at timestamptz
)
LANGUAGE sql
AS $$
    SELECT id, version, title, body, published_at
      FROM terms_version
     WHERE active
     ORDER BY id DESC
     LIMIT 1;
$$;

-- ---------------------------------------------------------------- consent & terms
DROP FUNCTION IF EXISTS fn_form_accept_consent(integer, integer);
DROP FUNCTION IF EXISTS fn_form_accept_consent(integer, integer, smallint);

CREATE OR REPLACE FUNCTION fn_form_accept_consent(
    p_application_id   integer,
    p_candidate_id     integer,
    p_terms_version_id smallint DEFAULT NULL
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_app      integer;
    v_code     integer;
    v_terms_id smallint;
BEGIN
    -- Checked on the identifier, not on the absence of a code: a guard that returned no row at
    -- all would leave v_code NULL and read as "allowed".
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401);
        RETURN;
    END IF;

    IF p_terms_version_id IS NOT NULL THEN
        SELECT id INTO v_terms_id
          FROM terms_version
         WHERE id = p_terms_version_id AND active;

        IF v_terms_id IS NULL THEN
            RETURN QUERY SELECT 'The specified terms version does not exist or is not active.'::varchar, 40001;
            RETURN;
        END IF;
    ELSE
        SELECT id INTO v_terms_id
          FROM terms_version
         WHERE active
         ORDER BY id DESC
         LIMIT 1;
    END IF;

    UPDATE application
       SET consent_accepted_at = COALESCE(consent_accepted_at, now()),
           terms_version_id    = COALESCE(terms_version_id, v_terms_id),
           terms_accepted_at   = COALESCE(terms_accepted_at, now()),
           updated_at          = now()
     WHERE id = p_application_id;

    RETURN QUERY SELECT 'Consent and terms recorded.'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- what blocks the submission
-- The review screen reads this and fn_form_submit enforces the same rules below. Keeping the
-- list in one place stops the screen from telling the candidate they can send when they cannot.
--
-- These strings are in Spanish, unlike every other message in this codebase, because they are not
-- error codes for a client to branch on: ReviewStep renders them verbatim as the list of what the
-- candidate still has to do. They shipped in English and a candidate in Guatemala was reading
-- "Education status is required for Diversificado." Anything added here is candidate-facing copy.
DROP FUNCTION IF EXISTS fn_form_blockers(integer, integer);

CREATE OR REPLACE FUNCTION fn_form_blockers(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (blocker varchar)
LANGUAGE sql
AS $$
    -- 1. At least one job
    SELECT 'Agregue al menos un empleo.'::varchar
     WHERE EXISTS (SELECT 1 FROM application a
                    WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active)
       AND NOT EXISTS (SELECT 1 FROM job j WHERE j.application_id = p_application_id)

    UNION ALL
    -- 1b. Overlapping jobs. A save refuses them (42204), but a history saved before
    -- the rule may still hold a pair: it cannot be sent until one of the two is corrected, so
    -- what is submitted always passes the same rule a save does. One line per pair.
    SELECT ('Las fechas de «' || a.position_name || ' en ' || a.company_name || '» y «'
            || b.position_name || ' en ' || b.company_name
            || '» se superponen. Corrija una de las dos.')::varchar
      FROM job a
      JOIN job b ON b.application_id = a.application_id AND b.sort_order > a.sort_order
     WHERE a.application_id = p_application_id
       AND fn_form_jobs_overlap(a.start_date, a.end_date, b.start_date, b.end_date)
       AND EXISTS (SELECT 1 FROM application app
                    WHERE app.id = p_application_id AND app.candidate_id = p_candidate_id
                      AND app.active)

    UNION ALL
    -- 2. Required education levels (e.g. Diversificado)
    SELECT ('Complete su formación de nivel ' || el.name || '.')::varchar
      FROM education_level el
     WHERE el.active AND el.required
       AND EXISTS (SELECT 1 FROM application a
                    WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active)
       AND NOT EXISTS (SELECT 1 FROM education e
                        WHERE e.application_id = p_application_id
                          AND e.education_level_id = el.id)

    UNION ALL
    -- 3. Education status on all filled education levels
    SELECT ('Indique el estado de sus estudios de ' || el.name || '.')::varchar
      FROM education e
      JOIN education_level el ON el.id = e.education_level_id
     WHERE e.application_id = p_application_id
       AND e.education_status_id IS NULL
       AND EXISTS (SELECT 1 FROM application a
                    WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active)

    UNION ALL
    -- 4. Term progress on statuses that need term progress
    SELECT ('Indique en qué semestre o trimestre va en ' || el.name || '.')::varchar
      FROM education e
      JOIN education_level el ON el.id = e.education_level_id
      JOIN education_status es ON es.id = e.education_status_id
     WHERE e.application_id = p_application_id
       AND es.needs_term
       AND (e.term_regime IS NULL OR e.term_number IS NULL)
       AND EXISTS (SELECT 1 FROM application a
                    WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active)

    UNION ALL
    -- 5. Salary expectation
    SELECT 'Indique su expectativa salarial.'::varchar
      FROM application a
     WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active
       AND (a.salary_expectation IS NULL OR a.salary_expectation <= 0)

    UNION ALL
    -- 6. Consent declaration
    SELECT 'Acepte la declaración de consentimiento.'::varchar
      FROM application a
     WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active
       AND a.consent_accepted_at IS NULL

    UNION ALL
    -- 7. Terms and conditions
    SELECT 'Acepte los términos y condiciones.'::varchar
      FROM application a
     WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active
       AND (a.terms_version_id IS NULL OR a.terms_accepted_at IS NULL);
$$;

-- Does this application belong to the candidate at all? One question, one round trip.
CREATE OR REPLACE FUNCTION fn_form_readable_application(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (application_id integer, writable boolean)
LANGUAGE sql
AS $$
    SELECT a.id, (a.submitted_at IS NULL AND v.active AND v.open)
    FROM application a
    JOIN vacancy v ON v.id = a.vacancy_id
    WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active;
$$;

-- ---------------------------------------------------------------- submit
-- The one-way door. Validates what page saves deliberately let through, stamps submitted_at,
-- moves the status, and stores the flags the recruiter will see.
--
-- Flags are computed once here rather than on every dashboard read: they describe the form as
-- it was submitted, and recomputing them later against a moving "today" would change history.
CREATE OR REPLACE FUNCTION fn_form_submit(
    p_application_id integer,
    p_candidate_id   integer,
    p_flags          jsonb
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_app        integer;
    v_code       integer;
    v_missing    varchar;
    v_stamped    integer;
BEGIN
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401);
        RETURN;
    END IF;

    -- The same list the review screen shows, so the two can never disagree.
    SELECT b.blocker INTO v_missing
      FROM fn_form_blockers(p_application_id, p_candidate_id) b
     LIMIT 1;

    IF v_missing IS NOT NULL THEN
        RETURN QUERY SELECT v_missing, 42201;
        RETURN;
    END IF;

    -- The condition on submitted_at is the real gate: even with the row lock, making the stamp
    -- itself conditional means a second submit can never re-stamp an application that is
    -- already sent.
    UPDATE application a
       SET submitted_at = clock_timestamp(),
           status_id    = (SELECT s.id FROM application_status s WHERE s.code = 'COMPLETED'),
           updated_at   = clock_timestamp()
     WHERE a.id = p_application_id AND a.submitted_at IS NULL;

    GET DIAGNOSTICS v_stamped = ROW_COUNT;

    IF v_stamped = 0 THEN
        RETURN QUERY SELECT 'That form was already submitted.'::varchar, 40902;
        RETURN;
    END IF;

    -- Written only after the stamp took, so a losing racer contributes no flags at all.
    DELETE FROM application_flag WHERE application_id = p_application_id;

    INSERT INTO application_flag (application_id, flag_type_id, detail)
    SELECT p_application_id, ft.id, f.detail
      FROM jsonb_to_recordset(COALESCE(p_flags, '[]'::jsonb)) AS f(code varchar, detail text)
      JOIN flag_type ft ON ft.code = f.code AND ft.active;

    RETURN QUERY SELECT 'Form submitted.'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- salary expectation
CREATE OR REPLACE FUNCTION fn_form_save_salary_expectation(
    p_application_id     integer,
    p_candidate_id       integer,
    p_salary_expectation numeric
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_app  integer;
    v_code integer;
BEGIN
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401);
        RETURN;
    END IF;

    IF p_salary_expectation IS NOT NULL AND p_salary_expectation < 0 THEN
        RETURN QUERY SELECT 'Salary expectation cannot be negative.'::varchar, 40001;
        RETURN;
    END IF;

    UPDATE application
       SET salary_expectation = p_salary_expectation,
           updated_at         = now()
     WHERE id = p_application_id;

    RETURN QUERY SELECT 'Salary expectation saved.'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- photo
CREATE OR REPLACE FUNCTION fn_form_save_photo(
    p_application_id integer,
    p_candidate_id   integer,
    p_photo_path     varchar
)
RETURNS TABLE (message varchar, code integer, old_photo_path varchar)
LANGUAGE plpgsql
AS $$
DECLARE
    v_app      integer;
    v_code     integer;
    v_old_path varchar;
BEGIN
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401), NULL::varchar;
        RETURN;
    END IF;

    SELECT c.photo_path INTO v_old_path
      FROM candidate c
     WHERE c.id = p_candidate_id AND c.active;

    UPDATE candidate
       SET photo_path = p_photo_path,
           updated_at = now()
     WHERE id = p_candidate_id;

    RETURN QUERY SELECT 'Photo saved.'::varchar, NULL::integer, v_old_path;
END;
$$;

CREATE OR REPLACE FUNCTION fn_form_delete_photo(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (message varchar, code integer, old_photo_path varchar)
LANGUAGE plpgsql
AS $$
DECLARE
    v_app      integer;
    v_code     integer;
    v_old_path varchar;
BEGIN
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401), NULL::varchar;
        RETURN;
    END IF;

    SELECT c.photo_path INTO v_old_path
      FROM candidate c
     WHERE c.id = p_candidate_id AND c.active;

    UPDATE candidate
       SET photo_path = NULL,
           updated_at = now()
     WHERE id = p_candidate_id;

    RETURN QUERY SELECT 'Photo deleted.'::varchar, NULL::integer, v_old_path;
END;
$$;

CREATE OR REPLACE FUNCTION fn_form_get_photo(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (photo_path varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_exists boolean;
    v_path   varchar;
BEGIN
    SELECT true, c.photo_path INTO v_exists, v_path
      FROM application a
      JOIN candidate c ON c.id = a.candidate_id
     WHERE a.id = p_application_id
       AND (p_candidate_id IS NULL OR a.candidate_id = p_candidate_id)
       AND a.active AND c.active;

    IF NOT COALESCE(v_exists, false) THEN
        RETURN QUERY SELECT NULL::varchar, 40401;
        RETURN;
    END IF;

    IF v_path IS NULL OR v_path = '' THEN
        RETURN QUERY SELECT NULL::varchar, 40401;
        RETURN;
    END IF;

    RETURN QUERY SELECT v_path, NULL::integer;
END;
$$;
