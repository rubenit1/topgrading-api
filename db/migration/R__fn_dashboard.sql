-- R__fn_dashboard.sql
-- What the recruiter sees on opening the platform: how much work is waiting, where each process
-- is, and which candidates came back with something worth asking about.
--
-- The three recruiters share one database by design (spec §2), so nothing here filters by owner:
-- a process nobody is watching is exactly the one the dashboard has to surface.
--
-- Named operations, not a CRUD with `option` — see the registered exception in ARQUITECTURA §4.
-- Read-only: no error codes.

-- ---------------------------------------------------------------- indicators
-- Counted, never stored (3FN). Everything is derived at read time, so a number on screen can
-- never disagree with the rows behind it.
DROP FUNCTION IF EXISTS fn_dashboard_indicators();
DROP FUNCTION IF EXISTS fn_dashboard_indicators(integer);

CREATE OR REPLACE FUNCTION fn_dashboard_indicators(p_recruiter_id integer DEFAULT NULL)
RETURNS TABLE (
    open_vacancies       bigint,
    active_applications  bigint,
    awaiting_form        bigint,
    awaiting_evaluation  bigint,
    flagged              bigint,
    decided_last_30_days bigint
)
LANGUAGE sql
AS $$
    SELECT
        (SELECT count(*) FROM vacancy v WHERE v.active AND v.open AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id)),

        -- "Active" is the workflow sense: still moving. A closed process still exists.
        (SELECT count(*) FROM application a
           JOIN vacancy v ON v.id = a.vacancy_id
           JOIN application_status s ON s.id = a.status_id
          WHERE a.active AND s.code NOT IN ('ACCEPTED', 'REJECTED') AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id)),

        -- Waiting on the candidate.
        (SELECT count(*) FROM application a
           JOIN vacancy v ON v.id = a.vacancy_id
           JOIN application_status s ON s.id = a.status_id
          WHERE a.active AND s.code IN ('INVITED', 'FILLING') AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id)),

        -- Waiting on us: the form is in and nobody has closed the evaluation.
        (SELECT count(*) FROM application a
           JOIN vacancy v ON v.id = a.vacancy_id
           JOIN application_status s ON s.id = a.status_id
          WHERE a.active AND s.code IN ('COMPLETED', 'INTERVIEWING') AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id)),

        (SELECT count(DISTINCT f.application_id) FROM application_flag f
           JOIN application a ON a.id = f.application_id
           JOIN vacancy v ON v.id = a.vacancy_id
          WHERE a.active AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id)),

        (SELECT count(*) FROM application_evaluation e
           JOIN application a ON a.id = e.application_id
           JOIN vacancy v ON v.id = a.vacancy_id
          WHERE a.active AND e.decided_at >= now() - interval '30 days' AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id));
$$;

-- One row per state, including the states nobody is in: a pipeline that hides its empty stages
-- reads as if they did not exist.
DROP FUNCTION IF EXISTS fn_dashboard_pipeline();
DROP FUNCTION IF EXISTS fn_dashboard_pipeline(integer);

CREATE OR REPLACE FUNCTION fn_dashboard_pipeline(p_recruiter_id integer DEFAULT NULL)
RETURNS TABLE (
    status_code       varchar,
    status_name       varchar,
    sort_order        smallint,
    application_count bigint
)
LANGUAGE sql
AS $$
    SELECT s.code, s.name, s.sort_order,
           count(a.id) FILTER (WHERE a.active AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id))
      FROM application_status s
      LEFT JOIN application a ON a.status_id = s.id
      LEFT JOIN vacancy v ON v.id = a.vacancy_id
     WHERE s.active
     GROUP BY s.code, s.name, s.sort_order
     ORDER BY s.sort_order;
$$;

-- ---------------------------------------------------------------- flagged applications
-- Submitted forms carrying at least one inconsistency, newest first: gaps and overlaps are the
-- signal the method is built on, and they are worth a screen of their own rather than a column
-- the recruiter has to notice.
DROP FUNCTION IF EXISTS fn_dashboard_flagged_list(integer, integer);
DROP FUNCTION IF EXISTS fn_dashboard_flagged_list(integer, integer, integer);

CREATE OR REPLACE FUNCTION fn_dashboard_flagged_list(
    p_page         integer,
    p_page_size    integer,
    p_recruiter_id integer DEFAULT NULL
)
RETURNS TABLE (
    application_id integer,
    candidate_name varchar,
    position_name  varchar,
    client_name    varchar,
    status_code    varchar,
    status_name    varchar,
    submitted_at   timestamptz,
    flag_count     bigint,
    flag_codes     varchar[],
    total_count    bigint
)
LANGUAGE sql
AS $$
    WITH flagged AS (
        SELECT a.id, u.full_name, v.position_name, cl.name AS client_name,
               st.code AS status_code, st.name AS status_name, a.submitted_at,
               count(f.id) AS flag_count,
               array_agg(DISTINCT ft.code) AS flag_codes
          FROM application a
          JOIN application_flag f ON f.application_id = a.id
          JOIN flag_type ft ON ft.id = f.flag_type_id
          JOIN candidate c ON c.id = a.candidate_id
          JOIN app_user u ON u.id = c.app_user_id
          JOIN vacancy v ON v.id = a.vacancy_id
          JOIN client cl ON cl.id = v.client_id
          JOIN application_status st ON st.id = a.status_id
         WHERE a.active
           AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id)
         GROUP BY a.id, u.full_name, v.position_name, cl.name, st.code, st.name, a.submitted_at
    )
    SELECT f.id, f.full_name, f.position_name, f.client_name, f.status_code, f.status_name,
           f.submitted_at, f.flag_count, f.flag_codes,
           count(*) OVER () AS total_count
      FROM flagged f
     ORDER BY f.submitted_at DESC NULLS LAST, f.id DESC
     -- The ceiling is repeated here on purpose: the DTO's [Range] guards the HTTP door, this
     -- guards the function. And the offset is bigint — computed in integer, a large page
     -- overflows and the caller gets a 500 with no error code instead of an empty page.
     LIMIT  LEAST(GREATEST(p_page_size, 1), 100)
    OFFSET (GREATEST(p_page, 1)::bigint - 1) * LEAST(GREATEST(p_page_size, 1), 100);
$$;
