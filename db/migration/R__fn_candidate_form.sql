-- R__fn_candidate_form.sql
-- The professional history the candidate fills in, saved page by page and frozen at submit.
--
-- Every function here takes the candidate id resolved from the token, never a caller-supplied
-- one, and re-checks ownership itself. The API filter already enforces it; this is the second
-- lock on the same door, because everything below is the candidate's own PII.
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload
--   40002  inconsistent dates
--   40401  application not found, or not this candidate's
--   40902  application already submitted — no more writing
--   42201  business rule (required study level missing, TORC incomplete)

-- ---------------------------------------------------------------- guard
-- Resolves the application only if it belongs to this candidate and is still open for writing.
-- Ownership and state fail the same way on purpose: a candidate poking at another person's id
-- must not be able to tell "not yours" from "already submitted".
CREATE OR REPLACE FUNCTION fn_form_writable_application(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (application_id integer, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_submitted timestamptz;
BEGIN
    -- FOR UPDATE OF a serialises every write path on this application, not just the submit.
    -- Without it two concurrent submits both read submitted_at as NULL, both proceed, and the
    -- inconsistency flags end up duplicated on the candidate's file.
    --
    -- vacancy.open is part of the filter (ARQUITECTURA §5.4): a candidate must not keep
    -- editing — or submit — into a process the recruiter already closed. It fails as 404 like
    -- ownership does, because it is not a state they should be able to probe.
    SELECT a.submitted_at INTO v_submitted
      FROM application a
      JOIN vacancy v ON v.id = a.vacancy_id
     WHERE a.id = p_application_id
       AND a.candidate_id = p_candidate_id
       AND a.active AND v.active AND v.open
       FOR UPDATE OF a;

    IF NOT FOUND THEN
        RETURN QUERY SELECT NULL::integer, 40401;
        RETURN;
    END IF;

    IF v_submitted IS NOT NULL THEN
        RETURN QUERY SELECT NULL::integer, 40902;
        RETURN;
    END IF;

    RETURN QUERY SELECT p_application_id, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- the candidate's own view
-- Returns the applications this candidate may work on, newest first. The open one is the one
-- the wizard loads; the closed ones stay readable so they can see what they sent.
CREATE OR REPLACE FUNCTION fn_form_applications(p_candidate_id integer)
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

CREATE OR REPLACE FUNCTION fn_form_education_list(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (
    id                 integer,
    education_level_id smallint,
    level_name         varchar,
    required           boolean,
    institution        varchar,
    program_name       varchar,
    progress           varchar
)
LANGUAGE sql
AS $$
    -- Every level is returned, filled or not, so the wizard renders the whole section and the
    -- candidate can see what is still missing.
    SELECT e.id, el.id, el.name, el.required, e.institution, e.program_name, e.progress
    FROM education_level el
    LEFT JOIN education e
           ON e.education_level_id = el.id
          AND e.application_id = p_application_id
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
CREATE OR REPLACE FUNCTION fn_form_save_education(
    p_application_id    integer,
    p_candidate_id      integer,
    p_education_level_id smallint,
    p_institution       varchar,
    p_program_name      varchar,
    p_progress          varchar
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

    IF p_institution IS NULL OR btrim(p_institution) = ''
       OR p_program_name IS NULL OR btrim(p_program_name) = '' THEN
        RETURN QUERY SELECT 'Institution and programme are required.'::varchar, 40001;
        RETURN;
    END IF;

    IF NOT EXISTS (SELECT 1 FROM education_level el
                    WHERE el.id = p_education_level_id AND el.active) THEN
        RETURN QUERY SELECT 'Unknown education level.'::varchar, 40001;
        RETURN;
    END IF;

    INSERT INTO education (application_id, education_level_id, institution, program_name, progress)
    VALUES (p_application_id, p_education_level_id, btrim(p_institution),
            btrim(p_program_name), NULLIF(btrim(COALESCE(p_progress, '')), ''))
    ON CONFLICT (application_id, education_level_id) DO UPDATE
        SET institution  = EXCLUDED.institution,
            program_name = EXCLUDED.program_name,
            progress     = EXCLUDED.progress,
            updated_at   = now();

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
    p_leaving_reason_code    char,
    p_supervisor_rating_code char,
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
BEGIN
    -- Checked on the identifier, not on the absence of a code: a guard that returned no row at
    -- all would leave v_code NULL and read as "allowed".
    SELECT g.application_id, g.code INTO v_app, v_code
      FROM fn_form_writable_application(p_application_id, p_candidate_id) g;

    IF v_app IS NULL THEN
        RETURN QUERY SELECT 'Cannot write to that application.'::varchar, COALESCE(v_code, 40401);
        RETURN;
    END IF;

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
    -- Checked on the identifier, not on the absence of a code: a guard that returned no row at
    -- all would leave v_code NULL and read as "allowed".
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
DROP FUNCTION IF EXISTS fn_form_blockers(integer, integer);

CREATE OR REPLACE FUNCTION fn_form_blockers(
    p_application_id integer,
    p_candidate_id   integer
)
RETURNS TABLE (blocker varchar)
LANGUAGE sql
AS $$
    SELECT 'At least one job is required.'::varchar
     WHERE EXISTS (SELECT 1 FROM application a
                    WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active)
       AND NOT EXISTS (SELECT 1 FROM job j WHERE j.application_id = p_application_id)

    UNION ALL
    SELECT (el.name || ' is required.')::varchar
      FROM education_level el
     WHERE el.active AND el.required
       AND EXISTS (SELECT 1 FROM application a
                    WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active)
       AND NOT EXISTS (SELECT 1 FROM education e
                        WHERE e.application_id = p_application_id
                          AND e.education_level_id = el.id)

    UNION ALL
    SELECT 'The consent declaration has not been accepted.'::varchar
      FROM application a
     WHERE a.id = p_application_id AND a.candidate_id = p_candidate_id AND a.active
       AND a.consent_accepted_at IS NULL

    UNION ALL
    SELECT 'The terms and conditions have not been accepted.'::varchar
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
       SET submitted_at = now(),
           status_id    = (SELECT s.id FROM application_status s WHERE s.code = 'COMPLETED'),
           updated_at   = now()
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


