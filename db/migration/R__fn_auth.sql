-- R__fn_auth.sql
-- Authentication state transitions. Password hashing and verification stay in the API (BCrypt);
-- the database owns lockout, token rotation and reset-token lifecycle.
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40003  reset token unknown, expired or already used
--   40102  refresh token unknown, expired, revoked or already rotated
--   40302  operation aimed at an account whose role does not allow it
--   40401  user not found
--   42901  too many credential resends in rate-limit window (max 3 per 15 minutes)
--
-- Revocation reasons mirror Helpers/AuditAction.cs (RevokeReason).
-- These functions offer no 'D' option: nothing here is logically deleted.

-- ---------------------------------------------------------------- login lookup
-- Returns zero rows for an unknown e-mail. The caller must equalise the work it does in that
-- case, otherwise the endpoint becomes a registered-account oracle.
CREATE OR REPLACE FUNCTION fn_auth_get_login(p_email varchar)
RETURNS TABLE (
    id                   integer,
    full_name            varchar,
    email                varchar,
    password_hash        varchar,
    role_code            varchar,
    must_change_password boolean,
    password_expires_at  timestamptz,
    active               boolean,
    failed_login_count   smallint,
    locked_until         timestamptz
)
LANGUAGE sql
AS $$
    SELECT u.id, u.full_name, u.email, u.password_hash, r.code,
           u.must_change_password, u.password_expires_at, u.active,
           u.failed_login_count, u.locked_until
    FROM app_user u
    JOIN role r ON r.id = u.role_id
    WHERE lower(u.email) = lower(p_email);
$$;

-- Same shape, keyed by id: used after a refresh rotation and before a password change, where
-- the subject comes from the token and no e-mail is in hand.
CREATE OR REPLACE FUNCTION fn_auth_get_login_by_id(p_id integer)
RETURNS TABLE (
    id                   integer,
    full_name            varchar,
    email                varchar,
    password_hash        varchar,
    role_code            varchar,
    must_change_password boolean,
    password_expires_at  timestamptz,
    active               boolean,
    failed_login_count   smallint,
    locked_until         timestamptz
)
LANGUAGE sql
AS $$
    SELECT u.id, u.full_name, u.email, u.password_hash, r.code,
           u.must_change_password, u.password_expires_at, u.active,
           u.failed_login_count, u.locked_until
    FROM app_user u
    JOIN role r ON r.id = u.role_id
    WHERE u.id = p_id;
$$;

-- ---------------------------------------------------------------- login outcome
-- Lockout lives in the database so it survives restarts and is shared across replicas —
-- the in-memory rate limiter cannot do either.
CREATE OR REPLACE FUNCTION fn_auth_register_login_result(
    p_app_user_id  integer,
    p_success      boolean,
    p_max_attempts smallint,
    p_base_minutes smallint
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_locked_until timestamptz;
    v_count        smallint;
    v_overflow     integer;
BEGIN
    IF p_success THEN
        UPDATE app_user
           SET failed_login_count = 0, locked_until = NULL, last_login_at = now()
         WHERE id = p_app_user_id;
        RETURN QUERY SELECT 'OK'::varchar, NULL::integer;
        RETURN;
    END IF;

    SELECT locked_until INTO v_locked_until FROM app_user WHERE id = p_app_user_id;

    -- Already locked: do not extend it. Otherwise anyone who knows an e-mail address could keep
    -- that account locked forever just by sending garbage passwords.
    IF v_locked_until IS NOT NULL AND v_locked_until > now() THEN
        RETURN QUERY SELECT 'OK'::varchar, NULL::integer;
        RETURN;
    END IF;

    -- Saturating: the column is smallint, and an unbounded counter would eventually overflow
    -- and turn every later login attempt for that account into a 500.
    UPDATE app_user
       SET failed_login_count = LEAST(failed_login_count + 1, 1000)
     WHERE id = p_app_user_id
    RETURNING failed_login_count INTO v_count;

    IF v_count >= p_max_attempts THEN
        -- Exponential, capped so an account is never locked for days.
        v_overflow := LEAST(v_count - p_max_attempts, 6);
        UPDATE app_user
           SET locked_until = now() + (p_base_minutes * power(2, v_overflow)) * interval '1 minute'
         WHERE id = p_app_user_id;
    END IF;

    RETURN QUERY SELECT 'OK'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- refresh tokens
-- One login opens one family. family_id is the id of the first token, so no extra sequence.
CREATE OR REPLACE FUNCTION fn_auth_issue_refresh(
    p_app_user_id integer,
    p_token_hash  varchar,
    p_expires_at  timestamptz
)
RETURNS TABLE (message varchar, code integer, id integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_id integer;
BEGIN
    INSERT INTO refresh_token (app_user_id, family_id, token_hash, expires_at)
    VALUES (p_app_user_id, 0, p_token_hash, p_expires_at)
    RETURNING refresh_token.id INTO v_id;

    UPDATE refresh_token SET family_id = v_id WHERE refresh_token.id = v_id;

    RETURN QUERY SELECT 'OK'::varchar, NULL::integer, v_id;
END;
$$;

-- Rotation with reuse detection: presenting a token that was already rotated or revoked means
-- someone is replaying a stolen one, so the entire family dies and the user must log in again.
CREATE OR REPLACE FUNCTION fn_auth_rotate_refresh(
    p_old_hash   varchar,
    p_new_hash   varchar,
    p_expires_at timestamptz
)
RETURNS TABLE (message varchar, code integer, app_user_id integer, reuse_detected boolean)
LANGUAGE plpgsql
AS $$
DECLARE
    v_token   refresh_token%ROWTYPE;
    v_user    app_user%ROWTYPE;
    v_new_id  integer;
BEGIN
    -- FOR UPDATE serialises concurrent rotations of the same token. Without it two parallel
    -- requests both read revoked_at IS NULL, both rotate, and the replay of a stolen token
    -- goes undetected — exactly the attack this function exists to catch.
    SELECT * INTO v_token FROM refresh_token t WHERE t.token_hash = p_old_hash FOR UPDATE;

    IF NOT FOUND THEN
        RETURN QUERY SELECT 'Invalid session.'::varchar, 40102, NULL::integer, false;
        RETURN;
    END IF;

    IF v_token.revoked_at IS NOT NULL OR v_token.replaced_by_id IS NOT NULL THEN
        UPDATE refresh_token
           SET revoked_at = now(), revoked_reason = 'REUSE_DETECTED'
         WHERE family_id = v_token.family_id AND revoked_at IS NULL;

        RETURN QUERY SELECT 'Invalid session.'::varchar, 40102, v_token.app_user_id, true;
        RETURN;
    END IF;

    IF v_token.expires_at <= now() THEN
        RETURN QUERY SELECT 'Invalid session.'::varchar, 40102, v_token.app_user_id, false;
        RETURN;
    END IF;

    SELECT * INTO v_user FROM app_user u WHERE u.id = v_token.app_user_id;

    -- password_expires_at is checked here too: otherwise a candidate who logged in inside the
    -- 72 h window could keep rotating forever and the expiry would be decorative.
    IF NOT v_user.active
       OR (v_user.locked_until IS NOT NULL AND v_user.locked_until > now())
       OR (v_user.password_expires_at IS NOT NULL AND v_user.password_expires_at <= now())
    THEN
        RETURN QUERY SELECT 'Invalid session.'::varchar, 40102, v_token.app_user_id, false;
        RETURN;
    END IF;

    INSERT INTO refresh_token (app_user_id, family_id, token_hash, expires_at)
    VALUES (v_token.app_user_id, v_token.family_id, p_new_hash, p_expires_at)
    RETURNING refresh_token.id INTO v_new_id;

    UPDATE refresh_token
       SET revoked_at = now(), revoked_reason = 'ROTATED', replaced_by_id = v_new_id
     WHERE refresh_token.id = v_token.id;

    RETURN QUERY SELECT 'OK'::varchar, NULL::integer, v_token.app_user_id, false;
END;
$$;

CREATE OR REPLACE FUNCTION fn_auth_revoke_tokens(
    p_app_user_id integer,
    p_reason      varchar DEFAULT 'LOGOUT'
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
BEGIN
    UPDATE refresh_token
       SET revoked_at = now(), revoked_reason = p_reason
     WHERE app_user_id = p_app_user_id AND revoked_at IS NULL;

    RETURN QUERY SELECT 'OK'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- password changes
-- Every path that changes a password lands here: it clears the first-login flag and the
-- generated-password expiry, and kills every live session. Otherwise a stolen session would
-- outlive the very password change meant to cut it off.
CREATE OR REPLACE FUNCTION fn_auth_change_password(
    p_app_user_id integer,
    p_new_hash    varchar,
    p_reason      varchar DEFAULT 'PASSWORD_CHANGED'
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM app_user u WHERE u.id = p_app_user_id AND u.active) THEN
        RETURN QUERY SELECT 'User not found.'::varchar, 40401;
        RETURN;
    END IF;

    UPDATE app_user
       SET password_hash        = p_new_hash,
           must_change_password = false,
           password_expires_at  = NULL,
           failed_login_count   = 0,
           locked_until         = NULL,
           updated_at           = now()
     WHERE id = p_app_user_id;

    UPDATE refresh_token
       SET revoked_at = now(), revoked_reason = p_reason
     WHERE app_user_id = p_app_user_id AND revoked_at IS NULL;

    UPDATE password_reset_token
       SET used_at = now()
     WHERE app_user_id = p_app_user_id AND used_at IS NULL;

    RETURN QUERY SELECT 'Password updated.'::varchar, NULL::integer;
END;
$$;

-- Admin-initiated reset: sets a generated password, forces the change on next login and
-- applies the expiry. No reset link is created, so there is nothing to intercept.
CREATE OR REPLACE FUNCTION fn_auth_admin_reset_password(
    p_target_id  integer,
    p_new_hash   varchar,
    p_expires_at timestamptz,
    p_actor_id   integer
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM app_user u WHERE u.id = p_target_id AND u.active) THEN
        RETURN QUERY SELECT 'User not found.'::varchar, 40401;
        RETURN;
    END IF;

    UPDATE app_user
       SET password_hash        = p_new_hash,
           must_change_password = true,
           password_expires_at  = p_expires_at,
           failed_login_count   = 0,
           locked_until         = NULL,
           updated_at           = now(),
           updated_by           = p_actor_id
     WHERE id = p_target_id;

    UPDATE refresh_token
       SET revoked_at = now(), revoked_reason = 'PASSWORD_RESET'
     WHERE app_user_id = p_target_id AND revoked_at IS NULL;

    INSERT INTO credential_delivery (app_user_id, sent_by) VALUES (p_target_id, p_actor_id);

    RETURN QUERY SELECT 'Password reset.'::varchar, NULL::integer;
END;
$$;

-- Credential resend, restricted to candidates: a recruiter must never be able to regenerate
-- credentials for the owner or another recruiter. That case is admin-only reset.
CREATE OR REPLACE FUNCTION fn_auth_resend_candidate_credentials(
    p_target_id  integer,
    p_new_hash   varchar,
    p_expires_at timestamptz,
    p_actor_id   integer
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_role varchar;
BEGIN
    SELECT r.code INTO v_role
      FROM app_user u JOIN role r ON r.id = u.role_id
     WHERE u.id = p_target_id AND u.active;

    IF v_role IS NULL THEN
        RETURN QUERY SELECT 'User not found.'::varchar, 40401;
        RETURN;
    END IF;

    IF v_role <> 'CANDIDATE' THEN
        RETURN QUERY SELECT 'Credentials can only be resent to candidates.'::varchar, 40302;
        RETURN;
    END IF;

    IF (SELECT count(*) FROM credential_delivery
         WHERE app_user_id = p_target_id AND sent_at > now() - interval '15 minutes') >= 3 THEN
        RETURN QUERY SELECT 'Too many credential resends. Please wait a few minutes.'::varchar, 42901;
        RETURN;
    END IF;

    RETURN QUERY SELECT * FROM fn_auth_admin_reset_password(
        p_target_id, p_new_hash, p_expires_at, p_actor_id);
END;
$$;

-- ---------------------------------------------------------------- self-service reset
-- Returns the same shape whether or not the e-mail exists; the caller must not branch its
-- response on this, or the endpoint becomes a registered-account oracle.
CREATE OR REPLACE FUNCTION fn_auth_create_reset_token(
    p_email      varchar,
    p_token_hash varchar,
    p_expires_at timestamptz,
    p_ip         varchar
)
RETURNS TABLE (message varchar, code integer, app_user_id integer, full_name varchar)
LANGUAGE plpgsql
AS $$
DECLARE
    v_user app_user%ROWTYPE;
BEGIN
    SELECT * INTO v_user FROM app_user u WHERE lower(u.email) = lower(p_email) AND u.active;

    IF NOT FOUND THEN
        RETURN QUERY SELECT 'OK'::varchar, NULL::integer, NULL::integer, NULL::varchar;
        RETURN;
    END IF;

    -- Only the newest link stays usable.
    UPDATE password_reset_token
       SET used_at = now()
     WHERE password_reset_token.app_user_id = v_user.id AND used_at IS NULL;

    INSERT INTO password_reset_token (app_user_id, token_hash, expires_at, requested_ip)
    VALUES (v_user.id, p_token_hash, p_expires_at, p_ip);

    RETURN QUERY SELECT 'OK'::varchar, NULL::integer, v_user.id, v_user.full_name;
END;
$$;

CREATE OR REPLACE FUNCTION fn_auth_consume_reset_token(
    p_token_hash varchar,
    p_new_hash   varchar
)
RETURNS TABLE (message varchar, code integer, app_user_id integer)
LANGUAGE plpgsql
AS $$
DECLARE
    v_token password_reset_token%ROWTYPE;
    v_code  integer;
BEGIN
    -- FOR UPDATE so two parallel submissions of the same link cannot both succeed.
    SELECT * INTO v_token
      FROM password_reset_token t
     WHERE t.token_hash = p_token_hash
       FOR UPDATE;

    -- Unknown, spent and expired are indistinguishable on purpose.
    IF NOT FOUND OR v_token.used_at IS NOT NULL OR v_token.expires_at <= now() THEN
        RETURN QUERY SELECT 'Invalid or expired link.'::varchar, 40003, NULL::integer;
        RETURN;
    END IF;

    -- Burn the link first and on its own row: if the password change below fails (deactivated
    -- account, for instance), the link must still be dead. Relying on change_password to mark
    -- it would leave a live, reusable token behind whenever that call errors out.
    UPDATE password_reset_token SET used_at = now() WHERE id = v_token.id;

    SELECT c.code INTO v_code
      FROM fn_auth_change_password(v_token.app_user_id, p_new_hash, 'PASSWORD_RESET') c;

    IF v_code IS NOT NULL THEN
        RETURN QUERY SELECT 'Invalid or expired link.'::varchar, 40003, NULL::integer;
        RETURN;
    END IF;

    RETURN QUERY SELECT 'Password updated.'::varchar, NULL::integer, v_token.app_user_id;
END;
$$;

-- ---------------------------------------------------------------- audit
CREATE OR REPLACE FUNCTION fn_audit_write(
    p_app_user_id integer,
    p_action      varchar,
    p_entity_name varchar DEFAULT NULL,
    p_entity_id   integer DEFAULT NULL,
    p_ip_address  varchar DEFAULT NULL,
    p_user_agent  varchar DEFAULT NULL,
    p_detail      jsonb   DEFAULT NULL
)
RETURNS TABLE (message varchar, code integer)
LANGUAGE plpgsql
AS $$
BEGIN
    INSERT INTO audit_event (app_user_id, action, entity_name, entity_id,
                             ip_address, user_agent, detail)
    VALUES (p_app_user_id, p_action, p_entity_name, p_entity_id,
            p_ip_address, left(p_user_agent, 300), p_detail);

    RETURN QUERY SELECT 'OK'::varchar, NULL::integer;
END;
$$;

-- ---------------------------------------------------------------- own profile
-- What GET /api/auth/me shows the caller about themselves. Deliberately narrower than
-- fn_auth_get_login_by_id: no hash, no e-mail, no lockout counters — nothing the web needs to
-- decide what to render. Zero rows for an unknown or deactivated account.
CREATE OR REPLACE FUNCTION fn_auth_get_profile(p_id integer)
RETURNS TABLE (
    full_name            varchar,
    role_code            varchar,
    must_change_password boolean
)
LANGUAGE sql
STABLE
AS $$
    SELECT u.full_name, r.code, u.must_change_password
    FROM app_user u
    JOIN role r ON r.id = u.role_id
    WHERE u.id = p_id AND u.active;
$$;
