-- R__fn_crud_app_user.sql
-- CRUD for app_user. Repeatable: safe to re-run.
--
-- option: C create | R list active | I get by id | U update | D deactivate (logical)
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload (required argument missing / unknown role)
--   40401  not found (absent or already inactive)
--   40302  role change refused (candidate account cannot become staff)
--   40906  that e-mail already belongs to another account
--
-- Reads never return password_hash: credentials are only read by fn_auth_get_login.

CREATE OR REPLACE FUNCTION fn_crud_app_user(
    p_option              char(1),
    p_id                  integer      DEFAULT NULL,
    p_full_name           varchar(200) DEFAULT NULL,
    p_email               varchar(254) DEFAULT NULL,
    p_password_hash       varchar(255) DEFAULT NULL,
    p_role_code           varchar(20)  DEFAULT NULL,
    p_must_change         boolean      DEFAULT NULL,
    p_password_expires_at timestamptz  DEFAULT NULL,
    p_actor_id            integer      DEFAULT NULL
)
RETURNS TABLE (
    message              varchar,
    code                 integer,
    id                   integer,
    full_name            varchar,
    email                varchar,
    role_code            varchar,
    must_change_password boolean,
    active               boolean,
    last_login_at        timestamptz,
    created_at           timestamptz
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_role_id       smallint;
    v_new_id        integer;
    v_current_role  varchar;
BEGIN
    IF p_option = 'C' THEN
        IF p_full_name IS NULL OR p_email IS NULL OR p_password_hash IS NULL OR p_role_code IS NULL THEN
            RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001, NULL::integer,
                                NULL::varchar, NULL::varchar, NULL::varchar,
                                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;
            RETURN;
        END IF;

        SELECT r.id INTO v_role_id FROM role r WHERE r.code = p_role_code AND r.active;
        IF v_role_id IS NULL THEN
            RETURN QUERY SELECT 'Unknown role.'::varchar, 40001, NULL::integer,
                                NULL::varchar, NULL::varchar, NULL::varchar,
                                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;
            RETURN;
        END IF;

        IF EXISTS (SELECT 1 FROM app_user u WHERE lower(u.email) = lower(p_email)) THEN
            RETURN QUERY SELECT 'E-mail already registered.'::varchar, 40906, NULL::integer,
                                NULL::varchar, NULL::varchar, NULL::varchar,
                                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;
            RETURN;
        END IF;

        INSERT INTO app_user (full_name, email, password_hash, role_id,
                              must_change_password, password_expires_at, created_by)
        VALUES (p_full_name, lower(p_email), p_password_hash, v_role_id,
                COALESCE(p_must_change, true), p_password_expires_at, p_actor_id)
        RETURNING app_user.id INTO v_new_id;

        RETURN QUERY SELECT 'User created.'::varchar, NULL::integer, v_new_id,
                            NULL::varchar, NULL::varchar, NULL::varchar,
                            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;

    ELSIF p_option = 'R' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, u.id, u.full_name, u.email, r.code,
                   u.must_change_password, u.active, u.last_login_at, u.created_at
            FROM app_user u
            JOIN role r ON r.id = u.role_id
            WHERE u.active
              AND (p_role_code IS NULL OR r.code = p_role_code)
            ORDER BY u.full_name;

    ELSIF p_option = 'I' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, u.id, u.full_name, u.email, r.code,
                   u.must_change_password, u.active, u.last_login_at, u.created_at
            FROM app_user u
            JOIN role r ON r.id = u.role_id
            WHERE u.id = p_id;

    ELSIF p_option = 'U' THEN
        IF NOT EXISTS (SELECT 1 FROM app_user u WHERE u.id = p_id AND u.active) THEN
            RETURN QUERY SELECT 'User not found.'::varchar, 40401, NULL::integer,
                                NULL::varchar, NULL::varchar, NULL::varchar,
                                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;
            RETURN;
        END IF;

        IF p_email IS NOT NULL AND EXISTS (
            SELECT 1 FROM app_user u WHERE lower(u.email) = lower(p_email) AND u.id <> p_id)
        THEN
            RETURN QUERY SELECT 'E-mail already registered.'::varchar, 40906, NULL::integer,
                                NULL::varchar, NULL::varchar, NULL::varchar,
                                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;
            RETURN;
        END IF;

        -- A NULL role means "leave it alone", so editing a candidate's name or e-mail never
        -- forces the caller to send a staff role and silently promote the account.
        IF p_role_code IS NOT NULL THEN
            SELECT r.code INTO v_current_role
              FROM app_user u JOIN role r ON r.id = u.role_id
             WHERE u.id = p_id;

            IF v_current_role = 'CANDIDATE' AND p_role_code <> 'CANDIDATE' THEN
                RETURN QUERY SELECT 'A candidate account cannot be turned into staff.'::varchar,
                                    40302, NULL::integer,
                                    NULL::varchar, NULL::varchar, NULL::varchar,
                                    NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;
                RETURN;
            END IF;

            SELECT r.id INTO v_role_id FROM role r WHERE r.code = p_role_code AND r.active;
            IF v_role_id IS NULL THEN
                RETURN QUERY SELECT 'Unknown role.'::varchar, 40001, NULL::integer,
                                    NULL::varchar, NULL::varchar, NULL::varchar,
                                    NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;
                RETURN;
            END IF;

            -- A role change must not leave the old privileges alive in an unexpired access token.
            IF v_current_role <> p_role_code THEN
                PERFORM fn_auth_revoke_tokens(p_id, 'ROLE_CHANGED');
            END IF;
        END IF;

        UPDATE app_user u
           SET full_name  = COALESCE(p_full_name, u.full_name),
               email      = COALESCE(lower(p_email), u.email),
               role_id    = COALESCE(v_role_id, u.role_id),
               updated_at = now(),
               updated_by = p_actor_id
         WHERE u.id = p_id;

        RETURN QUERY SELECT 'User updated.'::varchar, NULL::integer, p_id,
                            NULL::varchar, NULL::varchar, NULL::varchar,
                            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;

    ELSIF p_option = 'D' THEN
        IF NOT EXISTS (SELECT 1 FROM app_user u WHERE u.id = p_id AND u.active) THEN
            RETURN QUERY SELECT 'User not found.'::varchar, 40401, NULL::integer,
                                NULL::varchar, NULL::varchar, NULL::varchar,
                                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;
            RETURN;
        END IF;

        UPDATE app_user u
           SET active = false, updated_at = now(), updated_by = p_actor_id
         WHERE u.id = p_id;

        -- A deactivated account must not keep a live session.
        UPDATE refresh_token t
           SET revoked_at = now(), revoked_reason = 'USER_DEACTIVATED'
         WHERE t.app_user_id = p_id AND t.revoked_at IS NULL;

        RETURN QUERY SELECT 'User deactivated.'::varchar, NULL::integer, p_id,
                            NULL::varchar, NULL::varchar, NULL::varchar,
                            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001, NULL::integer,
                            NULL::varchar, NULL::varchar, NULL::varchar,
                            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::timestamptz;
    END IF;
END;
$$;
