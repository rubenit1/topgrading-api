-- R__fn_crud_client.sql
-- CRUD and monthly history for the hiring companies Assertive recruits for. Repeatable: safe to re-run.
--
-- option: C create | R list (paged) | I get by id | U update | D deactivate | A reactivate
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload
--   40401  not found
--   40901  duplicate name or NIT
--   42201  business rule (deactivating a client that still has open vacancies)

CREATE OR REPLACE FUNCTION fn_crud_client(
    p_option          char(1),
    p_id              integer      DEFAULT NULL,
    p_name            varchar(200) DEFAULT NULL,
    p_contact_name    varchar(200) DEFAULT NULL,
    p_contact_phone_1 varchar(20)  DEFAULT NULL,
    p_contact_phone_2 varchar(20)  DEFAULT NULL,
    p_email           varchar(254) DEFAULT NULL,
    p_nit             varchar(15)  DEFAULT NULL,
    p_page            integer      DEFAULT 1,
    p_page_size       integer      DEFAULT 20,
    p_actor_id        integer      DEFAULT NULL
)
RETURNS TABLE (
    message         varchar,
    code            integer,
    id              integer,
    name            varchar,
    contact_name    varchar,
    contact_phone_1 varchar,
    contact_phone_2 varchar,
    email           varchar,
    nit             varchar,
    vacancy_count   bigint,
    open_count      bigint,
    active          boolean,
    created_at      timestamptz,
    total_count     bigint
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_new_id          integer;
    v_open            bigint;
    v_offset          integer;
    v_name            varchar(200) := NULLIF(btrim(p_name), '');
    v_contact_name    varchar(200) := NULLIF(btrim(p_contact_name), '');
    v_contact_phone_1 varchar(20)  := NULLIF(btrim(p_contact_phone_1), '');
    v_contact_phone_2 varchar(20)  := NULLIF(btrim(p_contact_phone_2), '');
    v_email           varchar(254) := NULLIF(btrim(p_email), '');
    v_nit             varchar(15)  := NULLIF(btrim(p_nit), '');
BEGIN
    IF p_option = 'C' THEN
        IF v_name IS NULL THEN
            RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        -- The unique indices are the real guarantee; this check produces friendlier answers.
        BEGIN
            INSERT INTO client (
                name, contact_name, contact_phone_1, contact_phone_2, email, nit, created_by
            ) VALUES (
                v_name, v_contact_name, v_contact_phone_1, v_contact_phone_2, v_email, v_nit, p_actor_id
            )
            RETURNING client.id INTO v_new_id;
        EXCEPTION WHEN unique_violation THEN
            RETURN QUERY SELECT 'That client or NIT already exists.'::varchar, 40901, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END;

        RETURN QUERY SELECT 'Client created.'::varchar, NULL::integer, v_new_id,
            NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
            NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;

    ELSIF p_option = 'R' THEN
        v_offset := GREATEST(COALESCE(p_page, 1) - 1, 0) * LEAST(GREATEST(COALESCE(p_page_size, 20), 1), 100);

        -- Counts are derived, never stored (3NF); the catalog list shows them next to each client.
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, c.id, c.name,
                   c.contact_name, c.contact_phone_1, c.contact_phone_2, c.email, c.nit,
                   (SELECT count(*) FROM vacancy v WHERE v.client_id = c.id AND v.active),
                   (SELECT count(*) FROM vacancy v WHERE v.client_id = c.id AND v.active AND v.open),
                   c.active, c.created_at,
                   count(*) OVER ()
            FROM client c
            WHERE c.active
            ORDER BY c.name
            OFFSET v_offset
            LIMIT LEAST(GREATEST(COALESCE(p_page_size, 20), 1), 100);

    ELSIF p_option = 'I' THEN
        -- Filters on active like the listing does: a logically deleted client must not stay
        -- readable by id while the list hides it.
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, c.id, c.name,
                   c.contact_name, c.contact_phone_1, c.contact_phone_2, c.email, c.nit,
                   (SELECT count(*) FROM vacancy v WHERE v.client_id = c.id AND v.active),
                   (SELECT count(*) FROM vacancy v WHERE v.client_id = c.id AND v.active AND v.open),
                   c.active, c.created_at, NULL::bigint
            FROM client c
            WHERE c.id = p_id AND c.active;

    ELSIF p_option = 'U' THEN
        IF NOT EXISTS (SELECT 1 FROM client c WHERE c.id = p_id AND c.active) THEN
            RETURN QUERY SELECT 'Client not found.'::varchar, 40401, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        BEGIN
            UPDATE client c
               SET name            = COALESCE(v_name, c.name),
                   contact_name    = v_contact_name,
                   contact_phone_1 = v_contact_phone_1,
                   contact_phone_2 = v_contact_phone_2,
                   email           = v_email,
                   nit             = v_nit,
                   updated_at      = now(),
                   updated_by      = p_actor_id
             WHERE c.id = p_id;
        EXCEPTION WHEN unique_violation THEN
            RETURN QUERY SELECT 'That client or NIT already exists.'::varchar, 40901, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END;

        RETURN QUERY SELECT 'Client updated.'::varchar, NULL::integer, p_id,
            NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
            NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;

    ELSIF p_option = 'D' THEN
        IF NOT EXISTS (SELECT 1 FROM client c WHERE c.id = p_id AND c.active) THEN
            RETURN QUERY SELECT 'Client not found.'::varchar, 40401, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        -- Retiring a client whose processes are still running would hide vacancies and
        -- candidates that are actively being worked on.
        SELECT count(*) INTO v_open
          FROM vacancy v WHERE v.client_id = p_id AND v.active AND v.open;

        IF v_open > 0 THEN
            RETURN QUERY SELECT
                ('This client still has ' || v_open || ' open vacancy(ies).')::varchar,
                42201, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        UPDATE client c
           SET active = false, updated_at = now(), updated_by = p_actor_id
         WHERE c.id = p_id;

        RETURN QUERY SELECT 'Client deactivated.'::varchar, NULL::integer, p_id,
            NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
            NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;

    ELSIF p_option = 'A' THEN
        -- Without this, a deactivation by mistake could only be undone with manual SQL in
        -- production: every other option requires the row to be active.
        IF NOT EXISTS (SELECT 1 FROM client c WHERE c.id = p_id AND NOT c.active) THEN
            RETURN QUERY SELECT 'Client not found or already active.'::varchar, 40401, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        BEGIN
            UPDATE client c
               SET active = true, updated_at = now(), updated_by = p_actor_id
             WHERE c.id = p_id;
        EXCEPTION WHEN unique_violation THEN
            -- Its name or NIT was taken by another client while it was retired.
            RETURN QUERY SELECT 'A different client now uses that name or NIT.'::varchar, 40901, NULL::integer,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
                NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END;

        RETURN QUERY SELECT 'Client reactivated.'::varchar, NULL::integer, p_id,
            NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
            NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001, NULL::integer,
            NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar, NULL::varchar,
            NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
    END IF;
END;
$$;

-- -----------------------------------------------------------------------------
-- Monthly candidate, vacancy and hiring history for a client company.
-- Calculated on the fly (3NF: derived data is never stored).
-- Uses generate_series with LEFT JOIN to guarantee zero-activity months are included without gaps.
-- -----------------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_client_monthly_history(
    p_client_id integer,
    p_months    integer DEFAULT 12
)
RETURNS TABLE (
    month           date,
    candidate_count bigint,
    vacancy_count   bigint,
    hired_count     bigint
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_months_count integer := LEAST(GREATEST(COALESCE(p_months, 12), 1), 36);
    v_end_month   date := date_trunc('month', now() AT TIME ZONE 'America/Guatemala')::date;
    v_start_month date := (date_trunc('month', now() AT TIME ZONE 'America/Guatemala') - ((p_months - 1) || ' months')::interval)::date;
BEGIN
    RETURN QUERY
    WITH months AS (
        SELECT date_trunc('month', s)::date AS m
        FROM generate_series(v_start_month::timestamptz, v_end_month::timestamptz, '1 month'::interval) s
    ),
    cands AS (
        SELECT date_trunc('month', a.created_at AT TIME ZONE 'America/Guatemala')::date AS m,
               count(*)::bigint AS count
        FROM application a
        JOIN vacancy v ON v.id = a.vacancy_id
        WHERE v.client_id = p_client_id
          AND (a.created_at AT TIME ZONE 'America/Guatemala') >= v_start_month
          AND (a.created_at AT TIME ZONE 'America/Guatemala') < (v_end_month + '1 month'::interval)
        GROUP BY 1
    ),
    vacs AS (
        SELECT date_trunc('month', v.created_at AT TIME ZONE 'America/Guatemala')::date AS m,
               count(*)::bigint AS count
        FROM vacancy v
        WHERE v.client_id = p_client_id
          AND (v.created_at AT TIME ZONE 'America/Guatemala') >= v_start_month
          AND (v.created_at AT TIME ZONE 'America/Guatemala') < (v_end_month + '1 month'::interval)
        GROUP BY 1
    ),
    hired AS (
        SELECT date_trunc('month', COALESCE(e.decided_at, a.updated_at, a.created_at) AT TIME ZONE 'America/Guatemala')::date AS m,
               count(*)::bigint AS count
        FROM application a
        JOIN vacancy v ON v.id = a.vacancy_id
        JOIN application_status st ON st.id = a.status_id
        LEFT JOIN application_evaluation e ON e.application_id = a.id
        WHERE v.client_id = p_client_id
          AND st.code = 'ACCEPTED'
          AND (COALESCE(e.decided_at, a.updated_at, a.created_at) AT TIME ZONE 'America/Guatemala') >= v_start_month
          AND (COALESCE(e.decided_at, a.updated_at, a.created_at) AT TIME ZONE 'America/Guatemala') < (v_end_month + '1 month'::interval)
        GROUP BY 1
    )
    SELECT m.m AS month,
           COALESCE(c.count, 0)::bigint AS candidate_count,
           COALESCE(v.count, 0)::bigint AS vacancy_count,
           COALESCE(h.count, 0)::bigint AS hired_count
    FROM months m
    LEFT JOIN cands c ON c.m = m.m
    LEFT JOIN vacs v ON v.m = m.m
    LEFT JOIN hired h ON h.m = m.m
    ORDER BY m.m ASC;
END;
$$;
