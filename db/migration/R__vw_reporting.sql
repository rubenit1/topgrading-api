-- R__vw_reporting.sql
-- Reporting view and functions for client report, recruiter report, and funnel report.
-- All timestamp groupings are converted to Guatemala local time (America/Guatemala - UTC-6).

CREATE OR REPLACE VIEW vw_reporting_application AS
SELECT
    a.id AS application_id,
    a.vacancy_id,
    v.position_name AS vacancy_name,
    v.open AS vacancy_open,
    v.created_at AS vacancy_created_at,
    (v.created_at AT TIME ZONE 'America/Guatemala') AS vacancy_created_at_local,
    date_trunc('month', v.created_at AT TIME ZONE 'America/Guatemala')::date AS vacancy_month_local,
    v.client_id,
    c.name AS client_name,
    v.recruiter_id,
    u.full_name AS recruiter_name,
    a.candidate_id,
    a.status_id,
    st.code AS status_code,
    st.name AS status_name,
    a.created_at AS application_created_at,
    (a.created_at AT TIME ZONE 'America/Guatemala') AS application_created_at_local,
    date_trunc('month', a.created_at AT TIME ZONE 'America/Guatemala')::date AS application_month_local,
    a.submitted_at,
    (a.submitted_at AT TIME ZONE 'America/Guatemala') AS submitted_at_local,
    CASE WHEN a.submitted_at IS NOT NULL THEN 1 ELSE 0 END AS is_submitted,
    e.exam_score,
    CASE WHEN e.application_id IS NOT NULL AND (e.exam_score IS NOT NULL OR e.decided_at IS NOT NULL OR st.code IN ('EVALUATED', 'PRESENTED', 'ACCEPTED', 'REJECTED')) THEN 1 ELSE 0 END AS is_evaluated,
    CASE WHEN st.code IN ('PRESENTED', 'ACCEPTED') THEN 1 ELSE 0 END AS is_presented,
    CASE WHEN st.code = 'ACCEPTED' THEN 1 ELSE 0 END AS is_hired,
    e.decided_at,
    (e.decided_at AT TIME ZONE 'America/Guatemala') AS decided_at_local,
    CASE WHEN a.submitted_at IS NOT NULL AND a.created_at IS NOT NULL
         THEN EXTRACT(EPOCH FROM (a.submitted_at - a.created_at)) / 3600.0
         ELSE NULL END AS hours_to_submit,
    CASE WHEN e.decided_at IS NOT NULL AND a.created_at IS NOT NULL
         THEN EXTRACT(EPOCH FROM (e.decided_at - a.created_at)) / 3600.0
         ELSE NULL END AS hours_to_decide
FROM application a
JOIN vacancy v ON v.id = a.vacancy_id
JOIN client c ON c.id = v.client_id
LEFT JOIN app_user u ON u.id = v.recruiter_id
JOIN application_status st ON st.id = a.status_id
LEFT JOIN application_evaluation e ON e.application_id = a.id
WHERE a.active;

-- 1. Report by client company
CREATE OR REPLACE FUNCTION fn_report_by_client(
    p_from      date DEFAULT NULL,
    p_to        date DEFAULT NULL,
    p_client_id integer DEFAULT NULL
)
RETURNS TABLE (
    client_id           integer,
    client_name         varchar(200),
    month               date,
    vacancies_opened    bigint,
    candidates_enrolled bigint,
    forms_submitted     bigint,
    evaluated_count     bigint,
    hired_count         bigint,
    avg_hours_to_submit numeric(10,2)
)
LANGUAGE plpgsql
STABLE
AS $$
DECLARE
    v_end_month   date := COALESCE(date_trunc('month', p_to)::date, date_trunc('month', now() AT TIME ZONE 'America/Guatemala')::date);
    v_start_month date := COALESCE(date_trunc('month', p_from)::date, (v_end_month - interval '11 months')::date);
BEGIN
    RETURN QUERY
    WITH target_clients AS (
        SELECT c.id, c.name
        FROM client c
        WHERE (p_client_id IS NULL OR c.id = p_client_id)
    ),
    months AS (
        SELECT date_trunc('month', s)::date AS m
        FROM generate_series(v_start_month::timestamptz, v_end_month::timestamptz, '1 month'::interval) s
    ),
    client_months AS (
        SELECT c.id AS c_id, c.name AS c_name, m.m
        FROM target_clients c
        CROSS JOIN months m
    ),
    vac_counts AS (
        SELECT v.client_id AS c_id,
               date_trunc('month', v.created_at AT TIME ZONE 'America/Guatemala')::date AS m,
               count(*)::bigint AS count
        FROM vacancy v
        WHERE v.active
          AND (p_client_id IS NULL OR v.client_id = p_client_id)
          AND (v.created_at AT TIME ZONE 'America/Guatemala') >= v_start_month
          AND (v.created_at AT TIME ZONE 'America/Guatemala') < (v_end_month + interval '1 month')
        GROUP BY v.client_id, 2
    ),
    app_metrics AS (
        SELECT
            r.client_id AS c_id,
            r.application_month_local AS m,
            count(*)::bigint AS candidates_enrolled,
            count(CASE WHEN r.is_submitted = 1 THEN 1 END)::bigint AS forms_submitted,
            count(CASE WHEN r.is_evaluated = 1 THEN 1 END)::bigint AS evaluated_count,
            count(CASE WHEN r.is_hired = 1 THEN 1 END)::bigint AS hired_count,
            round(avg(r.hours_to_submit)::numeric, 2) AS avg_hours_to_submit
        FROM vw_reporting_application r
        WHERE (p_client_id IS NULL OR r.client_id = p_client_id)
          AND r.application_created_at_local >= v_start_month
          AND r.application_created_at_local < (v_end_month + interval '1 month')
        GROUP BY r.client_id, r.application_month_local
    )
    SELECT
        cm.c_id AS client_id,
        cm.c_name AS client_name,
        cm.m AS month,
        COALESCE(vc.count, 0)::bigint AS vacancies_opened,
        COALESCE(am.candidates_enrolled, 0)::bigint AS candidates_enrolled,
        COALESCE(am.forms_submitted, 0)::bigint AS forms_submitted,
        COALESCE(am.evaluated_count, 0)::bigint AS evaluated_count,
        COALESCE(am.hired_count, 0)::bigint AS hired_count,
        am.avg_hours_to_submit
    FROM client_months cm
    LEFT JOIN vac_counts vc ON vc.c_id = cm.c_id AND vc.m = cm.m
    LEFT JOIN app_metrics am ON am.c_id = cm.c_id AND am.m = cm.m
    ORDER BY cm.c_name ASC, cm.m ASC;
END;
$$;

-- 2. Report by recruiter (workload distribution)
CREATE OR REPLACE FUNCTION fn_report_by_recruiter(
    p_from         date DEFAULT NULL,
    p_to           date DEFAULT NULL,
    p_recruiter_id integer DEFAULT NULL
)
RETURNS TABLE (
    recruiter_id        integer,
    recruiter_name      varchar(200),
    month               date,
    vacancies_opened    bigint,
    candidates_enrolled bigint,
    forms_submitted     bigint,
    evaluated_count     bigint,
    hired_count         bigint,
    avg_hours_to_submit numeric(10,2)
)
LANGUAGE plpgsql
STABLE
AS $$
DECLARE
    v_end_month   date := COALESCE(date_trunc('month', p_to)::date, date_trunc('month', now() AT TIME ZONE 'America/Guatemala')::date);
    v_start_month date := COALESCE(date_trunc('month', p_from)::date, (v_end_month - interval '11 months')::date);
BEGIN
    RETURN QUERY
    WITH target_recruiters AS (
        SELECT u.id, u.full_name
        FROM app_user u
        JOIN role ro ON ro.id = u.role_id
        WHERE ro.code IN ('ADMIN', 'RECRUITER')
          AND (p_recruiter_id IS NULL OR u.id = p_recruiter_id)
    ),
    months AS (
        SELECT date_trunc('month', s)::date AS m
        FROM generate_series(v_start_month::timestamptz, v_end_month::timestamptz, '1 month'::interval) s
    ),
    recruiter_months AS (
        SELECT r.id AS r_id, r.full_name AS r_name, m.m
        FROM target_recruiters r
        CROSS JOIN months m
    ),
    vac_counts AS (
        SELECT v.recruiter_id AS r_id,
               date_trunc('month', v.created_at AT TIME ZONE 'America/Guatemala')::date AS m,
               count(*)::bigint AS count
        FROM vacancy v
        WHERE v.active
          AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id)
          AND (v.created_at AT TIME ZONE 'America/Guatemala') >= v_start_month
          AND (v.created_at AT TIME ZONE 'America/Guatemala') < (v_end_month + interval '1 month')
        GROUP BY v.recruiter_id, 2
    ),
    app_metrics AS (
        SELECT
            r.recruiter_id AS r_id,
            r.application_month_local AS m,
            count(*)::bigint AS candidates_enrolled,
            count(CASE WHEN r.is_submitted = 1 THEN 1 END)::bigint AS forms_submitted,
            count(CASE WHEN r.is_evaluated = 1 THEN 1 END)::bigint AS evaluated_count,
            count(CASE WHEN r.is_hired = 1 THEN 1 END)::bigint AS hired_count,
            round(avg(r.hours_to_submit)::numeric, 2) AS avg_hours_to_submit
        FROM vw_reporting_application r
        WHERE r.recruiter_id IS NOT NULL
          AND (p_recruiter_id IS NULL OR r.recruiter_id = p_recruiter_id)
          AND r.application_created_at_local >= v_start_month
          AND r.application_created_at_local < (v_end_month + interval '1 month')
        GROUP BY r.recruiter_id, r.application_month_local
    )
    SELECT
        rm.r_id AS recruiter_id,
        rm.r_name AS recruiter_name,
        rm.m AS month,
        COALESCE(vc.count, 0)::bigint AS vacancies_opened,
        COALESCE(am.candidates_enrolled, 0)::bigint AS candidates_enrolled,
        COALESCE(am.forms_submitted, 0)::bigint AS forms_submitted,
        COALESCE(am.evaluated_count, 0)::bigint AS evaluated_count,
        COALESCE(am.hired_count, 0)::bigint AS hired_count,
        am.avg_hours_to_submit
    FROM recruiter_months rm
    LEFT JOIN vac_counts vc ON vc.r_id = rm.r_id AND vc.m = rm.m
    LEFT JOIN app_metrics am ON am.r_id = rm.r_id AND am.m = rm.m
    ORDER BY rm.r_name ASC, rm.m ASC;
END;
$$;

-- 3. Report funnel (stage conversion & timing)
CREATE OR REPLACE FUNCTION fn_report_funnel(
    p_from         date DEFAULT NULL,
    p_to           date DEFAULT NULL,
    p_client_id    integer DEFAULT NULL,
    p_recruiter_id integer DEFAULT NULL
)
RETURNS TABLE (
    total_enrolled      bigint,
    total_submitted     bigint,
    total_evaluated     bigint,
    total_presented     bigint,
    total_hired         bigint,
    pct_submitted       numeric(5,2),
    pct_evaluated       numeric(5,2),
    pct_presented       numeric(5,2),
    pct_hired           numeric(5,2),
    avg_hours_to_submit numeric(10,2),
    avg_hours_to_decide numeric(10,2)
)
LANGUAGE plpgsql
STABLE
AS $$
DECLARE
    v_end_date   date := COALESCE(p_to, (date_trunc('month', now() AT TIME ZONE 'America/Guatemala') + interval '1 month' - interval '1 day')::date);
    v_start_date date := COALESCE(p_from, (v_end_date - interval '11 months')::date);
    v_enrolled   bigint;
    v_submitted  bigint;
    v_evaluated  bigint;
    v_presented  bigint;
    v_hired      bigint;
    v_avg_submit numeric(10,2);
    v_avg_decide numeric(10,2);
BEGIN
    SELECT
        count(*)::bigint,
        count(CASE WHEN r.is_submitted = 1 THEN 1 END)::bigint,
        count(CASE WHEN r.is_evaluated = 1 THEN 1 END)::bigint,
        count(CASE WHEN r.is_presented = 1 THEN 1 END)::bigint,
        count(CASE WHEN r.is_hired = 1 THEN 1 END)::bigint,
        round(avg(r.hours_to_submit)::numeric, 2),
        round(avg(r.hours_to_decide)::numeric, 2)
    INTO
        v_enrolled,
        v_submitted,
        v_evaluated,
        v_presented,
        v_hired,
        v_avg_submit,
        v_avg_decide
    FROM vw_reporting_application r
    WHERE (p_client_id IS NULL OR r.client_id = p_client_id)
      AND (p_recruiter_id IS NULL OR r.recruiter_id = p_recruiter_id)
      AND r.application_created_at_local::date >= v_start_date
      AND r.application_created_at_local::date <= v_end_date;

    RETURN QUERY SELECT
        COALESCE(v_enrolled, 0)::bigint AS total_enrolled,
        COALESCE(v_submitted, 0)::bigint AS total_submitted,
        COALESCE(v_evaluated, 0)::bigint AS total_evaluated,
        COALESCE(v_presented, 0)::bigint AS total_presented,
        COALESCE(v_hired, 0)::bigint AS total_hired,
        CASE WHEN v_enrolled > 0 THEN round((v_submitted::numeric / v_enrolled::numeric) * 100.0, 2) ELSE 0.00 END AS pct_submitted,
        CASE WHEN v_enrolled > 0 THEN round((v_evaluated::numeric / v_enrolled::numeric) * 100.0, 2) ELSE 0.00 END AS pct_evaluated,
        CASE WHEN v_enrolled > 0 THEN round((v_presented::numeric / v_enrolled::numeric) * 100.0, 2) ELSE 0.00 END AS pct_presented,
        CASE WHEN v_enrolled > 0 THEN round((v_hired::numeric / v_enrolled::numeric) * 100.0, 2) ELSE 0.00 END AS pct_hired,
        v_avg_submit AS avg_hours_to_submit,
        v_avg_decide AS avg_hours_to_decide;
END;
$$;
