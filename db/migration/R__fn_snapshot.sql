-- R__fn_snapshot.sql
-- The data behind the Snapshot chart: header, the employment blocks that get drawn, and the
-- flags. Nothing here draws anything and nothing here computes the axes — the geometry is
-- business logic and lives in SnapshotBuilder, where it can be tested without a database.
--
-- Named operations, not a CRUD with `option` — see the registered exception in ARQUITECTURA §4.
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40401  application not found
--   40903  the candidate has not submitted yet — there is no history to draw

-- ---------------------------------------------------------------- header
-- One row always: either the header with code NULL, or NULLs with the reason it cannot be drawn.
-- The Snapshot needs the submitted form; before that the history is still being edited and a
-- chart drawn from it would contradict itself between one refresh and the next.
DROP FUNCTION IF EXISTS fn_snapshot_header(integer);

CREATE OR REPLACE FUNCTION fn_snapshot_header(p_application_id integer)
RETURNS TABLE (
    application_id     integer,
    candidate_id       integer,
    vacancy_id         integer,
    client_id          integer,
    candidate_name     varchar,
    client_name        varchar,
    position_name      varchar,
    status_code        varchar,
    status_name        varchar,
    submitted_at       timestamptz,
    competency_average numeric,
    exam_score         smallint,
    decision_reason    text,
    decided_at         timestamptz,
    salary_expectation numeric,
    has_photo          boolean,
    code               integer
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_submitted timestamptz;
    v_exists    boolean;
BEGIN
    SELECT true, a.submitted_at INTO v_exists, v_submitted
      FROM application a WHERE a.id = p_application_id AND a.active;

    IF NOT COALESCE(v_exists, false) THEN
        RETURN QUERY SELECT NULL::integer, NULL::integer, NULL::integer, NULL::integer, NULL::varchar,
                            NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                            NULL::timestamptz, NULL::numeric, NULL::smallint, NULL::text,
                            NULL::timestamptz, NULL::numeric, NULL::boolean, 40401;
        RETURN;
    END IF;

    IF v_submitted IS NULL THEN
        RETURN QUERY SELECT NULL::integer, NULL::integer, NULL::integer, NULL::integer, NULL::varchar,
                            NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                            NULL::timestamptz, NULL::numeric, NULL::smallint, NULL::text,
                            NULL::timestamptz, NULL::numeric, NULL::boolean, 40903;
        RETURN;
    END IF;

    RETURN QUERY
        -- The DPI is deliberately absent: this header is what gets exported and sent to the
        -- client company, and their identity document is not theirs to receive.
        SELECT a.id, c.id, a.vacancy_id, cl.id, u.full_name, cl.name, v.position_name,
               st.code, st.name, a.submitted_at,
               (SELECT round(avg(s.score), 2) FROM application_competency_score s
                 WHERE s.application_id = a.id),
               e.exam_score, e.decision_reason, e.decided_at, a.salary_expectation,
               (c.photo_path IS NOT NULL AND c.photo_path <> ''),
               NULL::integer
          FROM application a
          JOIN candidate c ON c.id = a.candidate_id
          JOIN app_user u ON u.id = c.app_user_id
          JOIN vacancy v ON v.id = a.vacancy_id
          JOIN client cl ON cl.id = v.client_id
          JOIN application_status st ON st.id = a.status_id
          LEFT JOIN application_evaluation e ON e.application_id = a.id
         WHERE a.id = p_application_id;
END;
$$;

-- ---------------------------------------------------------------- the blocks
-- INVARIANT: these two have no guard of their own. Nothing calls them without fn_snapshot_header
-- answering first, and that is what refuses an unsubmitted or soft-deleted application. Calling
-- them directly would draw a history that is still being edited.
-- One row per job, in the order they are drawn: chronological, not the order the candidate
-- happened to type them in. Each block carries its own colour for the performance band, so the
-- renderer never has to guess a palette.
-- El DROP no es decorativo: `CREATE OR REPLACE` no puede cambiar el tipo de retorno de una
-- función, y a ésta se le agregaron columnas (las del TORC). Contra una base vacía —la de los
-- tests, que Testcontainers levanta nueva— la función se crea por primera vez y nada falla; contra
-- una base que ya existe, Flyway aborta con "use DROP FUNCTION first" y el despliegue se cae.
-- Ninguna vista depende de ella y las funciones que la invocan no la referencian por dependencia,
-- así que el DROP es seguro.
DROP FUNCTION IF EXISTS fn_snapshot_job_list(integer);

CREATE OR REPLACE FUNCTION fn_snapshot_job_list(p_application_id integer)
RETURNS TABLE (
    job_id                    integer,
    sort_order                smallint,
    company_name              varchar,
    position_name             varchar,
    start_date                date,
    end_date                  date,
    monthly_salary            numeric,
    leaving_reason_code       char,
    leaving_reason_label      varchar,
    supervisor_rating_code    char,
    supervisor_rating_label   varchar,
    rating_color_hex          char,
    reference_outcome_code    char,
    reference_outcome_label   varchar,
    verified_rating_code      char,
    verified_rating_label     varchar,
    verified_rating_color_hex char,
    rating_matches            boolean,
    discrepancy               boolean
)
LANGUAGE sql
AS $$
    SELECT j.id, j.sort_order, j.company_name, j.position_name, j.start_date, j.end_date,
           j.monthly_salary, j.leaving_reason_code, lr.label,
           j.supervisor_rating_code, sr.label, sr.color_hex,
           rc.outcome_code, ro.label,
           rc.verified_rating_code, vsr.label, vsr.color_hex,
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
      JOIN leaving_reason lr    ON lr.code = j.leaving_reason_code
      JOIN supervisor_rating sr ON sr.code = j.supervisor_rating_code
      LEFT JOIN reference_check rc ON rc.job_id = j.id
      LEFT JOIN reference_outcome ro ON ro.code = rc.outcome_code
      LEFT JOIN supervisor_rating vsr ON vsr.code = rc.verified_rating_code
     WHERE j.application_id = p_application_id
     ORDER BY j.start_date, j.sort_order;
$$;

-- The inconsistencies recorded at submit. Gaps are recomputed for drawing, but these are what
-- was true of the form as it was sent, and that is what the recruiter was warned about.
CREATE OR REPLACE FUNCTION fn_snapshot_flag_list(p_application_id integer)
RETURNS TABLE (code varchar, name varchar, detail text)
LANGUAGE sql
AS $$
    SELECT ft.code, ft.name, f.detail
      FROM application_flag f
      JOIN flag_type ft ON ft.id = f.flag_type_id
     WHERE f.application_id = p_application_id
     ORDER BY ft.code, f.id;
$$;
