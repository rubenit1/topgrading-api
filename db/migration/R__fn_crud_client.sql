-- R__fn_crud_client.sql
-- CRUD for the hiring companies Assertive recruits for. Repeatable: safe to re-run.
--
-- option: C create | R list (paged) | I get by id | U update | D deactivate | A reactivate
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload
--   40401  not found
--   40901  duplicate name
--   42201  business rule (deactivating a client that still has open vacancies)

CREATE OR REPLACE FUNCTION fn_crud_client(
    p_option    char(1),
    p_id        integer      DEFAULT NULL,
    p_name      varchar(200) DEFAULT NULL,
    p_page      integer      DEFAULT 1,
    p_page_size integer      DEFAULT 20,
    p_actor_id  integer      DEFAULT NULL
)
RETURNS TABLE (
    message       varchar,
    code          integer,
    id            integer,
    name          varchar,
    vacancy_count bigint,
    open_count    bigint,
    active        boolean,
    created_at    timestamptz,
    total_count   bigint
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_new_id integer;
    v_open   bigint;
    v_offset integer;
BEGIN
    IF p_option = 'C' THEN
        IF p_name IS NULL OR btrim(p_name) = '' THEN
            RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001, NULL::integer,
                NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        -- The unique index is the real guarantee; this check only produces a friendlier answer
        -- in the common case. The handler below covers the race the check cannot.
        BEGIN
            INSERT INTO client (name, created_by) VALUES (btrim(p_name), p_actor_id)
            RETURNING client.id INTO v_new_id;
        EXCEPTION WHEN unique_violation THEN
            RETURN QUERY SELECT 'That client already exists.'::varchar, 40901, NULL::integer,
                NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END;

        RETURN QUERY SELECT 'Client created.'::varchar, NULL::integer, v_new_id,
            NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;

    ELSIF p_option = 'R' THEN
        v_offset := GREATEST(COALESCE(p_page, 1) - 1, 0) * LEAST(GREATEST(COALESCE(p_page_size, 20), 1), 100);

        -- Counts are derived, never stored (3NF); the dashboard shows them next to each client.
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, c.id, c.name,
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
                   (SELECT count(*) FROM vacancy v WHERE v.client_id = c.id AND v.active),
                   (SELECT count(*) FROM vacancy v WHERE v.client_id = c.id AND v.active AND v.open),
                   c.active, c.created_at, NULL::bigint
            FROM client c
            WHERE c.id = p_id AND c.active;

    ELSIF p_option = 'U' THEN
        IF NOT EXISTS (SELECT 1 FROM client c WHERE c.id = p_id AND c.active) THEN
            RETURN QUERY SELECT 'Client not found.'::varchar, 40401, NULL::integer,
                NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        BEGIN
            UPDATE client c
               SET name       = COALESCE(btrim(p_name), c.name),
                   updated_at = now(),
                   updated_by = p_actor_id
             WHERE c.id = p_id;
        EXCEPTION WHEN unique_violation THEN
            RETURN QUERY SELECT 'That client already exists.'::varchar, 40901, NULL::integer,
                NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END;

        RETURN QUERY SELECT 'Client updated.'::varchar, NULL::integer, p_id,
            NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;

    ELSIF p_option = 'D' THEN
        IF NOT EXISTS (SELECT 1 FROM client c WHERE c.id = p_id AND c.active) THEN
            RETURN QUERY SELECT 'Client not found.'::varchar, 40401, NULL::integer,
                NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        -- Retiring a client whose processes are still running would hide vacancies and
        -- candidates that are actively being worked on.
        SELECT count(*) INTO v_open
          FROM vacancy v WHERE v.client_id = p_id AND v.active AND v.open;

        IF v_open > 0 THEN
            RETURN QUERY SELECT
                ('This client still has ' || v_open || ' open vacancy(ies).')::varchar,
                42201, NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        UPDATE client c
           SET active = false, updated_at = now(), updated_by = p_actor_id
         WHERE c.id = p_id;

        RETURN QUERY SELECT 'Client deactivated.'::varchar, NULL::integer, p_id,
            NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;

    ELSIF p_option = 'A' THEN
        -- Without this, a deactivation by mistake could only be undone with manual SQL in
        -- production: every other option requires the row to be active.
        IF NOT EXISTS (SELECT 1 FROM client c WHERE c.id = p_id AND NOT c.active) THEN
            RETURN QUERY SELECT 'Client not found or already active.'::varchar, 40401, NULL::integer,
                NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END IF;

        BEGIN
            UPDATE client c
               SET active = true, updated_at = now(), updated_by = p_actor_id
             WHERE c.id = p_id;
        EXCEPTION WHEN unique_violation THEN
            -- Its name was taken by a new client while it was retired.
            RETURN QUERY SELECT 'A different client now uses that name.'::varchar, 40901, NULL::integer,
                NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
            RETURN;
        END;

        RETURN QUERY SELECT 'Client reactivated.'::varchar, NULL::integer, p_id,
            NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001, NULL::integer,
            NULL::varchar, NULL::bigint, NULL::bigint, NULL::boolean, NULL::timestamptz, NULL::bigint;
    END IF;
END;
$$;
