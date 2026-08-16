-- R__fn_permissions.sql
-- Permissions resolution, matrix inspection, and transactional override management.
--
-- Error codes registered:
--   40401: User not found
--   42250: Cannot modify your own permissions
--   42251: Operation would leave system without an active permission administrator
--   42252: Cannot grant a permission you do not possess
--   40301: Forbidden - Permission required

-- -----------------------------------------------------------------------------
-- fn_user_get_effective_permissions
-- -----------------------------------------------------------------------------
DROP FUNCTION IF EXISTS fn_user_get_effective_permissions(integer);

CREATE OR REPLACE FUNCTION fn_user_get_effective_permissions(p_user_id integer)
RETURNS TABLE (
    permission_code varchar(60)
)
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
AS $$
BEGIN
    RETURN QUERY
    WITH role_perms AS (
        SELECT p.id AS permission_id, p.code AS permission_code
          FROM app_user u
          JOIN role_permission rp ON rp.role_id = u.role_id
          JOIN permission p ON p.id = rp.permission_id AND p.active
         WHERE u.id = p_user_id AND u.active
    ),
    effective AS (
        -- Role permissions unless explicitly revoked with granted = false
        SELECT rp.permission_code
          FROM role_perms rp
         WHERE NOT EXISTS (
             SELECT 1 FROM user_permission up
              WHERE up.app_user_id = p_user_id
                AND up.permission_id = rp.permission_id
                AND up.granted = false
         )
        UNION
        -- Explicitly granted permissions with granted = true
        SELECT p.code AS permission_code
          FROM user_permission up
          JOIN app_user u ON u.id = up.app_user_id AND u.active
          JOIN permission p ON p.id = up.permission_id AND p.active
         WHERE up.app_user_id = p_user_id AND up.granted = true
    )
    SELECT e.permission_code FROM effective e ORDER BY e.permission_code;
END;
$$;

-- -----------------------------------------------------------------------------
-- fn_user_get_permissions_matrix
-- -----------------------------------------------------------------------------
DROP FUNCTION IF EXISTS fn_user_get_permissions_matrix(integer);

CREATE OR REPLACE FUNCTION fn_user_get_permissions_matrix(p_user_id integer)
RETURNS TABLE (
    permission_id    smallint,
    code             varchar(60),
    name             varchar(100),
    description      text,
    category         varchar(50),
    sort_order       smallint,
    from_role        boolean,
    granted_override boolean,
    effective        boolean
)
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
AS $$
DECLARE
    v_role_id smallint;
BEGIN
    SELECT u.role_id INTO v_role_id
      FROM app_user u
     WHERE u.id = p_user_id;

    RETURN QUERY
    SELECT
        p.id AS permission_id,
        p.code,
        p.name,
        p.description,
        p.category,
        p.sort_order,
        EXISTS (
            SELECT 1 FROM role_permission rp
             WHERE rp.role_id = v_role_id AND rp.permission_id = p.id
        ) AS from_role,
        up.granted AS granted_override,
        CASE
            WHEN up.granted IS NOT NULL THEN up.granted
            ELSE COALESCE((EXISTS (
                SELECT 1 FROM role_permission rp
                 WHERE rp.role_id = v_role_id AND rp.permission_id = p.id
            )), false)
        END AS effective
      FROM permission p
      LEFT JOIN user_permission up
             ON up.app_user_id = p_user_id AND up.permission_id = p.id
     WHERE p.active
     ORDER BY p.category, p.sort_order, p.id;
END;
$$;

-- -----------------------------------------------------------------------------
-- fn_user_save_permissions
-- -----------------------------------------------------------------------------
DROP FUNCTION IF EXISTS fn_user_save_permissions(integer, integer, jsonb);

CREATE OR REPLACE FUNCTION fn_user_save_permissions(
    p_target_user_id integer,
    p_actor_user_id  integer,
    p_overrides      jsonb
)
RETURNS TABLE (
    message varchar(200),
    code    integer
)
LANGUAGE plpgsql
SECURITY DEFINER
AS $$
DECLARE
    v_target_exists       boolean;
    v_perm_manage_id      smallint;
    v_admin_count         integer;
    v_elem                jsonb;
    v_perm_id             smallint;
    v_granted             boolean;
    v_actor_has_perm      boolean;
BEGIN
    -- Guard 1: Anti-self-elevation / Anti-self-modification
    IF p_target_user_id = p_actor_user_id THEN
        RETURN QUERY SELECT 'Cannot modify your own permissions'::varchar(200), 42250;
        RETURN;
    END IF;

    -- Guard 2: Target user must exist and be active
    SELECT EXISTS (SELECT 1 FROM app_user WHERE id = p_target_user_id AND active)
      INTO v_target_exists;

    IF NOT v_target_exists THEN
        RETURN QUERY SELECT 'User not found'::varchar(200), 40401;
        RETURN;
    END IF;

    -- Guard 3: Actor must have effective PERMISSION_MANAGE
    SELECT EXISTS (
        SELECT 1 FROM fn_user_get_effective_permissions(p_actor_user_id)
         WHERE permission_code = 'PERMISSION_MANAGE'
    ) INTO v_actor_has_perm;

    IF NOT v_actor_has_perm THEN
        RETURN QUERY SELECT 'You do not have permission to manage permissions'::varchar(200), 40301;
        RETURN;
    END IF;

    -- Guard 4: Actor cannot grant permissions they do not possess
    FOR v_elem IN SELECT * FROM jsonb_array_elements(p_overrides)
    LOOP
        v_perm_id := COALESCE(v_elem->>'permissionId', v_elem->>'PermissionId')::smallint;
        v_granted := COALESCE(v_elem->>'granted', v_elem->>'Granted')::boolean;

        IF v_granted = true THEN
            IF NOT EXISTS (
                SELECT 1
                  FROM fn_user_get_effective_permissions(p_actor_user_id) eff
                  JOIN permission p ON p.code = eff.permission_code
                 WHERE p.id = v_perm_id
            ) THEN
                RETURN QUERY SELECT 'Cannot grant a permission you do not possess'::varchar(200), 42252;
                RETURN;
            END IF;
        END IF;
    END LOOP;

    -- Guard 5: Lock active users who have PERMISSION_MANAGE with FOR NO KEY UPDATE
    SELECT p.id INTO v_perm_manage_id FROM permission p WHERE p.code = 'PERMISSION_MANAGE';

    PERFORM u.id
       FROM app_user u
      WHERE u.active
        AND (
            EXISTS (
                SELECT 1 FROM role_permission rp
                 WHERE rp.role_id = u.role_id AND rp.permission_id = v_perm_manage_id
                    AND NOT EXISTS (
                        SELECT 1 FROM user_permission up
                         WHERE up.app_user_id = u.id AND up.permission_id = v_perm_manage_id AND up.granted = false
                    )
            )
            OR EXISTS (
                SELECT 1 FROM user_permission up
                 WHERE up.app_user_id = u.id AND up.permission_id = v_perm_manage_id AND up.granted = true
            )
        )
      FOR NO KEY UPDATE OF u;

    -- Apply overrides to user_permission
    FOR v_elem IN SELECT * FROM jsonb_array_elements(p_overrides)
    LOOP
        v_perm_id := COALESCE(v_elem->>'permissionId', v_elem->>'PermissionId')::smallint;
        IF (v_elem->>'granted' IS NULL AND v_elem->>'Granted' IS NULL) THEN
            DELETE FROM user_permission
             WHERE app_user_id = p_target_user_id AND permission_id = v_perm_id;
        ELSE
            v_granted := COALESCE(v_elem->>'granted', v_elem->>'Granted')::boolean;
            INSERT INTO user_permission (app_user_id, permission_id, granted, assigned_by, assigned_at)
            VALUES (p_target_user_id, v_perm_id, v_granted, p_actor_user_id, now())
            ON CONFLICT (app_user_id, permission_id)
            DO UPDATE SET granted = EXCLUDED.granted,
                          assigned_by = EXCLUDED.assigned_by,
                          assigned_at = EXCLUDED.assigned_at;
        END IF;
    END LOOP;

    -- Verify platform anti-lockout: at least 1 active user must still possess PERMISSION_MANAGE
    SELECT count(DISTINCT u.id)
      INTO v_admin_count
      FROM app_user u
     WHERE u.active
       AND (
           EXISTS (
               SELECT 1 FROM role_permission rp
                WHERE rp.role_id = u.role_id AND rp.permission_id = v_perm_manage_id
                  AND NOT EXISTS (
                      SELECT 1 FROM user_permission up
                       WHERE up.app_user_id = u.id AND up.permission_id = v_perm_manage_id AND up.granted = false
                  )
           )
           OR EXISTS (
               SELECT 1 FROM user_permission up
                WHERE up.app_user_id = u.id AND up.permission_id = v_perm_manage_id AND up.granted = true
           )
       );

    IF v_admin_count = 0 THEN
        RAISE EXCEPTION 'Operation would leave system without an active permission administrator'
            USING ERRCODE = 'P4251';
    END IF;

    -- Audit event
    INSERT INTO audit_event (
        app_user_id, action, entity_name, entity_id, detail
    ) VALUES (
        p_actor_user_id,
        'USER_PERMISSIONS_UPDATED',
        'app_user',
        p_target_user_id,
        jsonb_build_object('actor_id', p_actor_user_id, 'overrides', p_overrides)
    );

    RETURN QUERY SELECT 'Permissions updated successfully'::varchar(200), NULL::integer;
EXCEPTION
    WHEN SQLSTATE 'P4251' THEN
        RETURN QUERY SELECT 'Operation would leave system without an active permission administrator'::varchar(200), 42251;
END;
$$;
