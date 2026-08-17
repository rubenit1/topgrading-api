-- R__fn_crud_university.sql
-- University catalogue for candidate higher education degrees.
--
-- option: C create | R list | I get by id | U update | D deactivate | A reactivate
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload / invalid option
--   40401  university not found
--   40901  duplicate university name

DROP FUNCTION IF EXISTS fn_crud_university(char, smallint, varchar, boolean, integer);
DROP FUNCTION IF EXISTS fn_crud_university(char, smallint, varchar, integer);

CREATE OR REPLACE FUNCTION fn_crud_university(
    p_option           char(1),
    p_id               smallint     DEFAULT NULL,
    p_name             varchar(120) DEFAULT NULL,
    p_include_inactive boolean      DEFAULT false,
    p_actor_id         integer      DEFAULT NULL
)
RETURNS TABLE (
    message varchar,
    code    integer,
    id      smallint,
    name    varchar,
    active  boolean
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_id     smallint;
    v_active boolean;
BEGIN
    IF p_option = 'C' THEN
        IF p_name IS NULL OR btrim(p_name) = '' THEN
            RETURN QUERY SELECT 'University name is required.'::varchar, 40001::integer,
                                NULL::smallint, NULL::varchar, NULL::boolean;
            RETURN;
        END IF;

        IF EXISTS (SELECT 1 FROM university u WHERE lower(u.name) = lower(btrim(p_name))) THEN
            RETURN QUERY SELECT 'A university with that name already exists.'::varchar, 40901::integer,
                                NULL::smallint, NULL::varchar, NULL::boolean;
            RETURN;
        END IF;

        -- The unique index is the real guarantee; the check above only produces a friendlier
        -- answer. Without this handler two concurrent creates both clear the EXISTS and the
        -- loser surfaces a raw 23505 as a 500 instead of the documented 40901.
        BEGIN
            INSERT INTO university (name)
            VALUES (btrim(p_name))
            RETURNING university.id INTO v_id;
        EXCEPTION WHEN unique_violation THEN
            RETURN QUERY SELECT 'A university with that name already exists.'::varchar, 40901::integer,
                                NULL::smallint, NULL::varchar, NULL::boolean;
            RETURN;
        END;

        RETURN QUERY SELECT 'University created.'::varchar, NULL::integer,
                            v_id::smallint, btrim(p_name)::varchar, true::boolean;

    ELSIF p_option = 'R' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, u.id::smallint, u.name::varchar, u.active::boolean
            FROM university u
            WHERE (p_include_inactive OR u.active)
            ORDER BY u.name;

    ELSIF p_option = 'I' THEN
        -- Honours p_include_inactive exactly like 'R'. Without it, reading by id disclosed
        -- universities the listing deliberately hides from non-admins.
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, u.id::smallint, u.name::varchar, u.active::boolean
            FROM university u
            WHERE u.id = p_id AND (p_include_inactive OR u.active);

    ELSIF p_option = 'U' THEN
        IF NOT EXISTS (SELECT 1 FROM university u WHERE u.id = p_id) THEN
            RETURN QUERY SELECT 'University not found.'::varchar, 40401::integer,
                                NULL::smallint, NULL::varchar, NULL::boolean;
            RETURN;
        END IF;

        IF p_name IS NULL OR btrim(p_name) = '' THEN
            RETURN QUERY SELECT 'University name is required.'::varchar, 40001::integer,
                                NULL::smallint, NULL::varchar, NULL::boolean;
            RETURN;
        END IF;

        IF EXISTS (SELECT 1 FROM university u WHERE lower(u.name) = lower(btrim(p_name)) AND u.id <> p_id) THEN
            RETURN QUERY SELECT 'A university with that name already exists.'::varchar, 40901::integer,
                                NULL::smallint, NULL::varchar, NULL::boolean;
            RETURN;
        END IF;

        BEGIN
            UPDATE university u
               SET name = btrim(p_name)
             WHERE u.id = p_id
            RETURNING u.active INTO v_active;
        EXCEPTION WHEN unique_violation THEN
            RETURN QUERY SELECT 'A university with that name already exists.'::varchar, 40901::integer,
                                NULL::smallint, NULL::varchar, NULL::boolean;
            RETURN;
        END;

        RETURN QUERY SELECT 'University updated.'::varchar, NULL::integer,
                            p_id::smallint, btrim(p_name)::varchar, v_active::boolean;

    ELSIF p_option = 'D' THEN
        IF NOT EXISTS (SELECT 1 FROM university u WHERE u.id = p_id) THEN
            RETURN QUERY SELECT 'University not found.'::varchar, 40401::integer,
                                NULL::smallint, NULL::varchar, NULL::boolean;
            RETURN;
        END IF;

        UPDATE university u SET active = false WHERE u.id = p_id;

        RETURN QUERY SELECT 'University deactivated.'::varchar, NULL::integer,
                            p_id::smallint, (SELECT un.name FROM university un WHERE un.id = p_id)::varchar, false::boolean;

    ELSIF p_option = 'A' THEN
        IF NOT EXISTS (SELECT 1 FROM university u WHERE u.id = p_id) THEN
            RETURN QUERY SELECT 'University not found.'::varchar, 40401::integer,
                                NULL::smallint, NULL::varchar, NULL::boolean;
            RETURN;
        END IF;

        UPDATE university u SET active = true WHERE u.id = p_id;

        RETURN QUERY SELECT 'University reactivated.'::varchar, NULL::integer,
                            p_id::smallint, (SELECT un.name FROM university un WHERE un.id = p_id)::varchar, true::boolean;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001::integer,
                            NULL::smallint, NULL::varchar, NULL::boolean;
    END IF;
END;
$$;
