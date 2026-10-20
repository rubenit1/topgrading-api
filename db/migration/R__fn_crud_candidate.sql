-- R__fn_crud_candidate.sql
-- Candidates (the person) and applications (their participation in one vacancy).
--
-- The person persists across processes: the same DPI applying again reuses the account and its
-- credentials, and only a new application is created. Everything the candidate fills in and
-- everything the recruiter evaluates hangs from the application, never from the person.
--
-- option: R search (paged) | I get by id
-- Creation lives in fn_candidate_enrol, which needs the vacancy too.
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload
--   40401  not found
--   40901  duplicate with no field to point at (this candidate is already enrolled here)
--   40905  that national id already belongs to a registered person
--   40906  that e-mail already belongs to another account
--   42202  the vacancy is closed
--   42203  that person's account is deactivated
--   42901  too many credential resends in rate-limit window
--
-- 42202 y 42203 salían los dos como 42201, y el cliente no tenía cómo distinguirlos: la pantalla
-- de la vacante terminó diciéndole a la reclutadora que reabriera una vacante que estaba abierta.
-- Por lo mismo se partió 40901: el registro toma DPI y correo, y con un solo código la pantalla
-- sólo podía decir "el DPI o el correo ya existe", dejando a la reclutadora adivinar cuál corregir.

CREATE OR REPLACE FUNCTION fn_crud_candidate(
    p_option    char(1),
    p_id        integer DEFAULT NULL,
    p_search    varchar DEFAULT NULL,
    p_page      integer DEFAULT 1,
    p_page_size integer DEFAULT 20
)
RETURNS TABLE (
    message           varchar,
    code              integer,
    id                integer,
    app_user_id       integer,
    national_id       varchar,
    full_name         varchar,
    email             varchar,
    application_count bigint,
    open_count        bigint,
    last_activity_at  timestamptz,
    active            boolean,
    total_count       bigint
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_offset integer;
    v_term   varchar;
BEGIN
    IF p_option = 'R' THEN
        v_offset := GREATEST(COALESCE(p_page, 1) - 1, 0)
                    * LEAST(GREATEST(COALESCE(p_page_size, 20), 1), 100);
        v_term   := NULLIF(btrim(COALESCE(p_search, '')), '');

        RETURN QUERY
            -- The listing returns the LAST FOUR DIGITS, never the whole document: a paged dump
            -- of the roster would hand over everyone's identity document at once, but returning
            -- nothing at all left two candidates with similar names impossible to tell apart
            -- without opening each one. Four digits disambiguate a row and identify nobody on
            -- their own. The complete number stays with the single-record read, which is audited.
            SELECT NULL::varchar, NULL::integer, c.id, c.app_user_id,
                   right(c.national_id, 4)::varchar,
                   u.full_name, u.email,
                   (SELECT count(*) FROM application a WHERE a.candidate_id = c.id AND a.active),
                   (SELECT count(*) FROM application a
                     WHERE a.candidate_id = c.id AND a.active AND a.submitted_at IS NULL),
                   (SELECT max(a.created_at) FROM application a WHERE a.candidate_id = c.id),
                   c.active,
                   count(*) OVER ()
            FROM candidate c
            JOIN app_user u ON u.id = c.app_user_id
            WHERE c.active AND u.active
              AND (v_term IS NULL
                   OR c.national_id = v_term
                   OR u.email = lower(v_term)
                   -- Escaped: an unescaped '%' as the search term matches everyone and would
                   -- be recorded in the audit trail as an ordinary lookup.
                   OR u.full_name ILIKE '%' || replace(replace(replace(
                          v_term, '\', '\\'), '%', '\%'), '_', '\_') || '%' ESCAPE '\')
            ORDER BY u.full_name
            OFFSET v_offset
            LIMIT LEAST(GREATEST(COALESCE(p_page_size, 20), 1), 100);

    ELSIF p_option = 'I' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, c.id, c.app_user_id, c.national_id,
                   u.full_name, u.email,
                   (SELECT count(*) FROM application a WHERE a.candidate_id = c.id AND a.active),
                   (SELECT count(*) FROM application a
                     WHERE a.candidate_id = c.id AND a.active AND a.submitted_at IS NULL),
                   (SELECT max(a.created_at) FROM application a WHERE a.candidate_id = c.id),
                   c.active, NULL::bigint
            FROM candidate c
            JOIN app_user u ON u.id = c.app_user_id
            WHERE c.id = p_id AND c.active AND u.active;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001, NULL::integer, NULL::integer,
            NULL::varchar, NULL::varchar, NULL::varchar, NULL::bigint, NULL::bigint,
            NULL::timestamptz, NULL::boolean, NULL::bigint;
    END IF;
END;
$$;

-- ---------------------------------------------------------------- enrolment
-- One call does the whole thing: find the person by DPI or create them, then enrol them in the
-- vacancy. Splitting it would let a candidate exist with no process, or race two recruiters
-- into two accounts for the same person.
--
-- `credentials_needed` tells the API whether to generate and mail a password. It is true when
-- the account was just created, so a returning candidate keeps the one they already have, and
-- in one more case: an existing account that never got past its first sign-in and whose
-- temporary password already expired. That person has no way in (the login refuses an expired
-- password and they never chose one of their own), so enrolling them in silence would leave the
-- process waiting on someone who cannot open it. They get a fresh temporary password, mailed
-- once, to the address already on the account (never to the one typed in this request).
-- `person_created` se agregó al resultado: la pantalla tiene que saber si la persona tipeada se
-- creó o si el DPI ya era de alguien, y `credentials_needed` dejó de responder eso desde que una
-- cuenta existente puede recibir un acceso nuevo. Cambiar las columnas de salida exige DROP.
DROP FUNCTION IF EXISTS fn_candidate_enrol(varchar, varchar, varchar, integer, varchar, timestamptz, integer);

CREATE OR REPLACE FUNCTION fn_candidate_enrol(
    p_national_id   varchar,
    p_full_name     varchar,
    p_email         varchar,
    p_vacancy_id    integer,
    p_password_hash varchar,
    p_expires_at    timestamptz,
    p_actor_id      integer
)
RETURNS TABLE (
    message            varchar,
    code               integer,
    candidate_id       integer,
    application_id     integer,
    app_user_id        integer,
    credentials_needed boolean,
    person_created     boolean
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_reset_code   integer;
    v_candidate    candidate%ROWTYPE;
    v_user_id      integer;
    v_role_id      smallint;
    v_new_app      integer;
    v_new_person   boolean := false;
    v_reissue      boolean := false;
    v_owner        integer;
    v_depto        integer;
    v_muni         integer;
    v_check_digit  integer;
    v_sum          integer;
    v_max_munis    integer[] := ARRAY[17, 8, 16, 16, 13, 14, 19, 8, 24, 21, 9, 30, 32, 21, 8, 17, 14, 5, 11, 11, 7, 17];
BEGIN
    IF p_national_id IS NULL OR btrim(p_national_id) = ''
       OR p_full_name IS NULL OR btrim(p_full_name) = ''
       OR p_email IS NULL OR btrim(p_email) = '' OR p_vacancy_id IS NULL THEN
        RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001,
            NULL::integer, NULL::integer, NULL::integer, NULL::boolean, NULL::boolean;
        RETURN;
    END IF;

    IF p_national_id !~ '^\d{13}$' THEN
        RETURN QUERY SELECT 'Invalid national ID.'::varchar, 40001,
            NULL::integer, NULL::integer, NULL::integer, NULL::boolean, NULL::boolean;
        RETURN;
    END IF;

    v_depto := substring(p_national_id from 10 for 2)::integer;
    v_muni  := substring(p_national_id from 12 for 2)::integer;
    v_check_digit := substring(p_national_id from 9 for 1)::integer;

    IF v_depto < 1 OR v_depto > 22 OR v_muni < 1 OR v_muni > v_max_munis[v_depto] THEN
        RETURN QUERY SELECT 'Invalid national ID.'::varchar, 40001,
            NULL::integer, NULL::integer, NULL::integer, NULL::boolean, NULL::boolean;
        RETURN;
    END IF;

    v_sum := (substring(p_national_id from 1 for 1)::integer * 2)
           + (substring(p_national_id from 2 for 1)::integer * 3)
           + (substring(p_national_id from 3 for 1)::integer * 4)
           + (substring(p_national_id from 4 for 1)::integer * 5)
           + (substring(p_national_id from 5 for 1)::integer * 6)
           + (substring(p_national_id from 6 for 1)::integer * 7)
           + (substring(p_national_id from 7 for 1)::integer * 8)
           + (substring(p_national_id from 8 for 1)::integer * 9);

    IF (v_sum % 11) <> v_check_digit THEN
        RETURN QUERY SELECT 'Invalid national ID.'::varchar, 40001,
            NULL::integer, NULL::integer, NULL::integer, NULL::boolean, NULL::boolean;
        RETURN;
    END IF;

    IF NOT EXISTS (SELECT 1 FROM vacancy v WHERE v.id = p_vacancy_id AND v.active) THEN
        RETURN QUERY SELECT 'Vacancy not found.'::varchar, 40401,
            NULL::integer, NULL::integer, NULL::integer, NULL::boolean, NULL::boolean;
        RETURN;
    END IF;

    -- Enrolling into a closed process would create work nobody is going to look at.
    IF NOT EXISTS (SELECT 1 FROM vacancy v WHERE v.id = p_vacancy_id AND v.open) THEN
        RETURN QUERY SELECT 'That vacancy is closed.'::varchar, 42202,
            NULL::integer, NULL::integer, NULL::integer, NULL::boolean, NULL::boolean;
        RETURN;
    END IF;

    -- FOR UPDATE only locks an existing row, so it does nothing for a brand-new person.
    -- The advisory lock covers that gap: it serialises on the identity document itself, so two
    -- recruiters enrolling the same new DPI queue instead of racing into a unique violation.
    PERFORM pg_advisory_xact_lock(hashtext(btrim(p_national_id)));

    SELECT * INTO v_candidate FROM candidate c
     WHERE c.national_id = btrim(p_national_id) FOR UPDATE;

    IF FOUND THEN
        v_user_id := v_candidate.app_user_id;

        -- Enrolment NEVER rewrites the account's name or e-mail. Doing so let any recruiter
        -- point a stranger's account at an address they control just by knowing the DPI —
        -- which is public information — and then take it over through "forgot my password".
        -- Changing contact details is its own operation, audited and session-revoking.
        IF NOT EXISTS (SELECT 1 FROM app_user u WHERE u.id = v_user_id AND u.active) THEN
            RETURN QUERY SELECT 'That candidate''s account is deactivated.'::varchar, 42203,
                v_candidate.id, NULL::integer, v_user_id, false, false;
            RETURN;
        END IF;

        IF NOT v_candidate.active THEN
            UPDATE candidate SET active = true, updated_at = now(), updated_by = p_actor_id
             WHERE id = v_candidate.id;
        END IF;

        -- must_change_password with an expiry in the past is exactly "never signed in and the
        -- temporary password ran out": changing the password clears both columns.
        SELECT COALESCE(u.must_change_password
                        AND u.password_expires_at IS NOT NULL
                        AND u.password_expires_at <= now(), false)
          INTO v_reissue
          FROM app_user u WHERE u.id = v_user_id;
    ELSE
        IF EXISTS (SELECT 1 FROM app_user u WHERE lower(u.email) = lower(btrim(p_email))) THEN
            RETURN QUERY SELECT 'That e-mail belongs to another account.'::varchar, 40906,
                NULL::integer, NULL::integer, NULL::integer, NULL::boolean, NULL::boolean;
            RETURN;
        END IF;

        SELECT r.id INTO v_role_id FROM role r WHERE r.code = 'CANDIDATE';
        v_owner := NULL;

        INSERT INTO app_user (full_name, email, password_hash, role_id,
                              must_change_password, password_expires_at, created_by)
        VALUES (btrim(p_full_name), lower(btrim(p_email)), p_password_hash, v_role_id,
                true, p_expires_at, p_actor_id)
        RETURNING app_user.id INTO v_user_id;

        INSERT INTO candidate (app_user_id, national_id, created_by)
        VALUES (v_user_id, btrim(p_national_id), p_actor_id)
        RETURNING candidate.id INTO v_candidate.id;

        INSERT INTO credential_delivery (app_user_id, sent_by) VALUES (v_user_id, p_actor_id);
        v_new_person := true;
    END IF;

    IF EXISTS (SELECT 1 FROM application a
                WHERE a.candidate_id = v_candidate.id AND a.vacancy_id = p_vacancy_id) THEN
        RETURN QUERY SELECT 'This candidate is already enrolled in that vacancy.'::varchar, 40901,
            v_candidate.id, NULL::integer, v_user_id, false, false;
        RETURN;
    END IF;

    INSERT INTO application (candidate_id, vacancy_id, status_id, created_by)
    SELECT v_candidate.id, p_vacancy_id, s.id, p_actor_id
      FROM application_status s WHERE s.code = 'INVITED'
    RETURNING application.id INTO v_new_app;

    -- After the duplicate check on purpose: a rejected enrolment must not touch the password.
    -- Same operation as an admin reset (new hash, forced change, expiry, sessions revoked and a
    -- credential_delivery row), so the account ends up in the state the e-mail describes.
    -- Si el reinicio fallara, la inscripción no puede quedar a medias diciendo que mandó un acceso
    -- que no existe: se aborta y se deshace todo, la inscripción incluida.
    IF v_reissue THEN
        SELECT r.code INTO v_reset_code
          FROM fn_auth_admin_reset_password(v_user_id, p_password_hash, p_expires_at, p_actor_id) r;
        IF v_reset_code IS NOT NULL THEN
            RAISE EXCEPTION 'fn_candidate_enrol: credential reissue failed with code %', v_reset_code;
        END IF;
    END IF;

    RETURN QUERY SELECT 'Candidate enrolled.'::varchar, NULL::integer,
        v_candidate.id, v_new_app, v_user_id, (v_new_person OR v_reissue), v_new_person;
END;
$$;

-- ---------------------------------------------------------------- contact details
-- Changing the account a candidate signs in with is a security event, not an edit: whoever
-- controls that address controls the account through "forgot my password". So it is its own
-- operation, it revokes every live session, and it leaves the previous value in the audit trail.
CREATE OR REPLACE FUNCTION fn_candidate_update_contact(
    p_candidate_id integer,
    p_full_name    varchar,
    p_email        varchar,
    p_actor_id     integer
)
RETURNS TABLE (message varchar, code integer, email_changed boolean)
LANGUAGE plpgsql
AS $$
DECLARE
    v_user_id   integer;
    v_old_email varchar;
BEGIN
    IF p_full_name IS NULL OR btrim(p_full_name) = ''
       OR p_email IS NULL OR btrim(p_email) = '' THEN
        RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001, NULL::boolean;
        RETURN;
    END IF;

    SELECT c.app_user_id, u.email INTO v_user_id, v_old_email
      FROM candidate c JOIN app_user u ON u.id = c.app_user_id
     WHERE c.id = p_candidate_id AND c.active AND u.active;

    IF v_user_id IS NULL THEN
        RETURN QUERY SELECT 'Candidate not found.'::varchar, 40401, NULL::boolean;
        RETURN;
    END IF;

    IF EXISTS (SELECT 1 FROM app_user u
                WHERE lower(u.email) = lower(btrim(p_email)) AND u.id <> v_user_id) THEN
        RETURN QUERY SELECT 'That e-mail belongs to another account.'::varchar, 40906, NULL::boolean;
        RETURN;
    END IF;

    UPDATE app_user
       SET full_name = btrim(p_full_name), email = lower(btrim(p_email)),
           updated_at = now(), updated_by = p_actor_id
     WHERE id = v_user_id;

    IF lower(v_old_email) IS DISTINCT FROM lower(btrim(p_email)) THEN
        -- A session opened under the old address must not survive the change.
        UPDATE refresh_token
           SET revoked_at = now(), revoked_reason = 'EMAIL_CHANGED'
         WHERE app_user_id = v_user_id AND revoked_at IS NULL;

        PERFORM fn_audit_write(p_actor_id, 'CANDIDATE_EMAIL_CHANGED', 'candidate',
                               p_candidate_id, NULL, NULL,
                               jsonb_build_object('previous_email', v_old_email));

        RETURN QUERY SELECT 'Contact details updated.'::varchar, NULL::integer, true;
        RETURN;
    END IF;

    RETURN QUERY SELECT 'Contact details updated.'::varchar, NULL::integer, false;
END;
$$;

-- ---------------------------------------------------------------- credentials
-- Takes the candidate id and resolves the account itself. The generic version takes an
-- app_user id, and candidate.id and app_user.id come from independent sequences: passing one
-- where the other is expected silently targets a different person.
CREATE OR REPLACE FUNCTION fn_candidate_resend_credentials(
    p_candidate_id  integer,
    p_password_hash varchar,
    p_expires_at    timestamptz,
    p_actor_id      integer
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_user_id integer;
BEGIN
    SELECT c.app_user_id INTO v_user_id
      FROM candidate c WHERE c.id = p_candidate_id AND c.active;

    IF v_user_id IS NULL THEN
        RETURN QUERY SELECT 'Candidate not found.'::varchar, 40401;
        RETURN;
    END IF;

    -- If all processes the candidate belongs to are closed, resending credentials makes no sense.
    IF NOT EXISTS (
        SELECT 1 FROM application a
        JOIN vacancy v ON v.id = a.vacancy_id
        WHERE a.candidate_id = p_candidate_id AND a.active AND v.active AND v.open
    ) THEN
        RETURN QUERY SELECT 'That candidate has no open vacancies.'::varchar, 42202;
        RETURN;
    END IF;

    -- Still goes through the role-checked function: defence in depth, not decoration.
    RETURN QUERY SELECT * FROM fn_auth_resend_candidate_credentials(
        v_user_id, p_password_hash, p_expires_at, p_actor_id);
END;
$$;

-- ---------------------------------------------------------------- applications
-- Error codes: 40001 invalid option, 40401 not found, 42201 invalid status transition
DROP FUNCTION IF EXISTS fn_crud_application(char, integer, integer, integer, varchar, integer, integer, integer);
DROP FUNCTION IF EXISTS fn_crud_application(char, integer, integer, integer, varchar, integer, integer, integer, integer, boolean);

CREATE OR REPLACE FUNCTION fn_crud_application(
    p_option       char(1),
    p_id           integer DEFAULT NULL,
    p_candidate_id integer DEFAULT NULL,
    p_vacancy_id   integer DEFAULT NULL,
    p_status_code  varchar DEFAULT NULL,
    p_page         integer DEFAULT 1,
    p_page_size    integer DEFAULT 20,
    p_actor_id     integer DEFAULT NULL,
    p_recruiter_id integer DEFAULT NULL,
    p_submitted    boolean DEFAULT NULL
)
RETURNS TABLE (
    message         varchar,
    code            integer,
    id              integer,
    candidate_id    integer,
    candidate_name  varchar,
    national_id     varchar,
    vacancy_id      integer,
    position_name   varchar,
    client_name     varchar,
    status_code     varchar,
    status_name     varchar,
    submitted_at    timestamptz,
    flag_count      bigint,
    created_at      timestamptz,
    total_count     bigint,
    vacancy_open    boolean
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_offset    integer;
    v_status_id smallint;
    v_current   varchar;
BEGIN
    IF p_option = 'R' THEN
        v_offset := GREATEST(COALESCE(p_page, 1) - 1, 0)
                    * LEAST(GREATEST(COALESCE(p_page_size, 20), 1), 100);

        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, a.id, a.candidate_id, u.full_name, c.national_id,
                   a.vacancy_id, v.position_name, cl.name, s.code, s.name, a.submitted_at,
                   (SELECT count(*) FROM application_flag f WHERE f.application_id = a.id),
                   a.created_at,
                   count(*) OVER (),
                   v.open
            FROM application a
            JOIN candidate c ON c.id = a.candidate_id
            JOIN app_user u ON u.id = c.app_user_id
            JOIN vacancy v ON v.id = a.vacancy_id
            JOIN client cl ON cl.id = v.client_id
            JOIN application_status s ON s.id = a.status_id
            WHERE a.active
              AND (p_vacancy_id IS NULL OR a.vacancy_id = p_vacancy_id)
              AND (p_candidate_id IS NULL OR a.candidate_id = p_candidate_id)
              AND (p_status_code IS NULL OR s.code = p_status_code)
              AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id)
              AND (p_submitted IS NULL OR (p_submitted = true AND a.submitted_at IS NOT NULL) OR (p_submitted = false AND a.submitted_at IS NULL))
            ORDER BY a.submitted_at ASC NULLS LAST, a.created_at ASC
            OFFSET v_offset
            LIMIT LEAST(GREATEST(COALESCE(p_page_size, 20), 1), 100);

    ELSIF p_option = 'I' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, a.id, a.candidate_id, u.full_name, c.national_id,
                   a.vacancy_id, v.position_name, cl.name, s.code, s.name, a.submitted_at,
                   (SELECT count(*) FROM application_flag f WHERE f.application_id = a.id),
                   a.created_at, NULL::bigint, v.open
            FROM application a
            JOIN candidate c ON c.id = a.candidate_id
            JOIN app_user u ON u.id = c.app_user_id
            JOIN vacancy v ON v.id = a.vacancy_id
            JOIN client cl ON cl.id = v.client_id
            JOIN application_status s ON s.id = a.status_id
            WHERE a.id = p_id AND a.active;

    ELSIF p_option = 'S' THEN
        -- Locked for the same reason the evaluation guard locks: read without it, this and
        -- fn_evaluation_decide can interleave and leave a signed decision sitting under an
        -- open status, editable again.
        SELECT s.code INTO v_current
          FROM application a JOIN application_status s ON s.id = a.status_id
         WHERE a.id = p_id AND a.active
           FOR NO KEY UPDATE OF a;

        IF v_current IS NULL THEN
            RETURN QUERY SELECT 'Application not found.'::varchar, 40401, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::integer, NULL::varchar,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::timestamptz, NULL::bigint,
                NULL::timestamptz, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        SELECT s.id INTO v_status_id FROM application_status s
         WHERE s.code = p_status_code AND s.active;

        IF v_status_id IS NULL THEN
            RETURN QUERY SELECT 'Unknown status.'::varchar, 40001, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::integer, NULL::varchar,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::timestamptz, NULL::bigint,
                NULL::timestamptz, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        -- The two states the candidate's own actions own are not the recruiter's to set:
        -- INVITED is where enrolment leaves it, and COMPLETED is stamped by the form submit
        -- together with submitted_at. Letting a recruiter set them by hand would produce a
        -- COMPLETED application with no submission behind it.
        IF p_status_code IN ('INVITED', 'FILLING', 'COMPLETED') THEN
            RETURN QUERY SELECT 'That status is set by the candidate''s own progress.'::varchar,
                42201, NULL::integer, NULL::integer, NULL::varchar, NULL::varchar, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::timestamptz,
                NULL::bigint, NULL::timestamptz, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        -- A decision that was already taken is not walked back through this endpoint: without
        -- this, REJECTED -> ACCEPTED -> INTERVIEWING all succeeded, reopening closed processes
        -- and undoing a hire. Correcting a genuine mistake is a deliberate data fix.
        IF v_current IN ('ACCEPTED', 'REJECTED') THEN
            RETURN QUERY SELECT
                ('This application is already ' || lower(v_current) || '; that decision is final.')::varchar,
                42201, NULL::integer, NULL::integer, NULL::varchar, NULL::varchar, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::timestamptz,
                NULL::bigint, NULL::timestamptz, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        -- Evaluation only starts once the candidate actually submitted.
        IF NOT EXISTS (SELECT 1 FROM application a
                        WHERE a.id = p_id AND a.submitted_at IS NOT NULL) THEN
            RETURN QUERY SELECT 'The candidate has not submitted the form yet.'::varchar, 42201,
                NULL::integer, NULL::integer, NULL::varchar, NULL::varchar, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::timestamptz,
                NULL::bigint, NULL::timestamptz, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        UPDATE application a
           SET status_id = v_status_id, updated_at = now(), updated_by = p_actor_id
         WHERE a.id = p_id;

        RETURN QUERY SELECT 'Status updated.'::varchar, NULL::integer, p_id,
            NULL::integer, NULL::varchar, NULL::varchar, NULL::integer, NULL::varchar,
            NULL::varchar, NULL::varchar, NULL::varchar, NULL::timestamptz, NULL::bigint,
            NULL::timestamptz, NULL::bigint, NULL::boolean;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001, NULL::integer,
            NULL::integer, NULL::varchar, NULL::varchar, NULL::integer, NULL::varchar,
            NULL::varchar, NULL::varchar, NULL::varchar, NULL::timestamptz, NULL::bigint,
            NULL::timestamptz, NULL::bigint, NULL::boolean;
    END IF;
END;
$$;

-- ---------------------------------------------------------------- independent candidate creation
-- Creates a person in the global pool without attaching them to any vacancy immediately.
-- If the candidate already exists (by DPI), returns code 40905 with their candidate_id.
CREATE OR REPLACE FUNCTION fn_candidate_create(
    p_national_id   varchar,
    p_full_name     varchar,
    p_email         varchar,
    p_password_hash varchar,
    p_expires_at    timestamptz,
    p_actor_id      integer
)
RETURNS TABLE (
    message            varchar,
    code               integer,
    candidate_id       integer,
    app_user_id        integer,
    credentials_needed boolean
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_candidate   candidate%ROWTYPE;
    v_user_id     integer;
    v_role_id     smallint;
    v_depto       integer;
    v_muni        integer;
    v_check_digit integer;
    v_sum         integer;
    v_max_munis   integer[] := ARRAY[17, 8, 16, 16, 13, 14, 19, 8, 24, 21, 9, 30, 32, 21, 8, 17, 14, 5, 11, 11, 7, 17];
BEGIN
    IF p_national_id IS NULL OR btrim(p_national_id) = ''
       OR p_full_name IS NULL OR btrim(p_full_name) = ''
       OR p_email IS NULL OR btrim(p_email) = '' THEN
        RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001,
            NULL::integer, NULL::integer, false;
        RETURN;
    END IF;

    IF p_national_id !~ '^\d{13}$' THEN
        RETURN QUERY SELECT 'Invalid national ID.'::varchar, 40001,
            NULL::integer, NULL::integer, false;
        RETURN;
    END IF;

    v_depto := substring(p_national_id from 10 for 2)::integer;
    v_muni  := substring(p_national_id from 12 for 2)::integer;
    v_check_digit := substring(p_national_id from 9 for 1)::integer;

    IF v_depto < 1 OR v_depto > 22 OR v_muni < 1 OR v_muni > v_max_munis[v_depto] THEN
        RETURN QUERY SELECT 'Invalid national ID.'::varchar, 40001,
            NULL::integer, NULL::integer, false;
        RETURN;
    END IF;

    v_sum := (substring(p_national_id from 1 for 1)::integer * 2)
           + (substring(p_national_id from 2 for 1)::integer * 3)
           + (substring(p_national_id from 3 for 1)::integer * 4)
           + (substring(p_national_id from 4 for 1)::integer * 5)
           + (substring(p_national_id from 5 for 1)::integer * 6)
           + (substring(p_national_id from 6 for 1)::integer * 7)
           + (substring(p_national_id from 7 for 1)::integer * 8)
           + (substring(p_national_id from 8 for 1)::integer * 9);

    IF (v_sum % 11) <> v_check_digit THEN
        RETURN QUERY SELECT 'Invalid national ID.'::varchar, 40001,
            NULL::integer, NULL::integer, false;
        RETURN;
    END IF;

    PERFORM pg_advisory_xact_lock(hashtext(btrim(p_national_id)));

    SELECT * INTO v_candidate FROM candidate c
     WHERE c.national_id = btrim(p_national_id) FOR UPDATE;

    -- Las dos colisiones se distinguen porque la pantalla las corrige distinto: un DPI repetido
    -- significa que la persona ya está en el banco (se la busca, no se la vuelve a crear), y un
    -- correo repetido significa que ese buzón es de otra cuenta (hay que escribir otro).
    IF FOUND THEN
        RETURN QUERY SELECT 'This candidate is already registered in the database.'::varchar, 40905,
            v_candidate.id, v_candidate.app_user_id, false;
        RETURN;
    END IF;

    IF EXISTS (SELECT 1 FROM app_user u WHERE lower(u.email) = lower(btrim(p_email))) THEN
        RETURN QUERY SELECT 'That e-mail belongs to another account.'::varchar, 40906,
            NULL::integer, NULL::integer, false;
        RETURN;
    END IF;

    SELECT r.id INTO v_role_id FROM role r WHERE r.code = 'CANDIDATE';

    INSERT INTO app_user (full_name, email, password_hash, role_id,
                          must_change_password, password_expires_at, created_by)
    VALUES (btrim(p_full_name), lower(btrim(p_email)), p_password_hash, v_role_id,
            true, p_expires_at, p_actor_id)
    RETURNING app_user.id INTO v_user_id;

    INSERT INTO candidate (app_user_id, national_id, created_by)
    VALUES (v_user_id, btrim(p_national_id), p_actor_id)
    RETURNING candidate.id INTO v_candidate.id;

    INSERT INTO credential_delivery (app_user_id, sent_by) VALUES (v_user_id, p_actor_id);

    RETURN QUERY SELECT 'Candidate registered in pool.'::varchar, NULL::integer,
        v_candidate.id, v_user_id, true;
END;
$$;

-- ---------------------------------------------------------------- get candidate photo
CREATE OR REPLACE FUNCTION fn_candidate_get_photo(
    p_candidate_id integer
)
RETURNS TABLE (photo_path varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_exists boolean;
    v_path   varchar;
BEGIN
    SELECT true, c.photo_path INTO v_exists, v_path
      FROM candidate c
     WHERE c.id = p_candidate_id AND c.active;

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


