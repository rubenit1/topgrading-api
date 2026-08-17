-- R__fn_crud_position_template.sql
-- Position templates and the competencies each one preloads into a vacancy.
--
-- option: R list | I get by id | U rename | S set competencies
-- There is no 'C' or 'D': the three templates (Administrative, Supervisory, Executive) are
-- fixed business categories, not user-managed rows. Creating a fourth is a spec change.
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload / invalid option
--   40401  template not found, or a competency in the list does not exist or is inactive

CREATE OR REPLACE FUNCTION fn_crud_position_template(
    p_option    char(1),
    p_id        smallint    DEFAULT NULL,
    p_name      varchar(80) DEFAULT NULL,
    p_actor_id  integer     DEFAULT NULL
)
RETURNS TABLE (
    message          varchar,
    code             integer,
    id               smallint,
    template_code    varchar,
    name             varchar,
    competency_count bigint,
    active           boolean
)
LANGUAGE plpgsql
AS $$
BEGIN
    IF p_option = 'R' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, pt.id, pt.code, pt.name,
                   (SELECT count(*) FROM position_template_competency ptc
                      JOIN competency c ON c.id = ptc.competency_id
                     WHERE ptc.position_template_id = pt.id AND c.active),
                   pt.active
            FROM position_template pt
            WHERE pt.active
            ORDER BY pt.id;

    ELSIF p_option = 'I' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, pt.id, pt.code, pt.name,
                   (SELECT count(*) FROM position_template_competency ptc
                      JOIN competency c ON c.id = ptc.competency_id
                     WHERE ptc.position_template_id = pt.id AND c.active),
                   pt.active
            FROM position_template pt
            WHERE pt.id = p_id;

    ELSIF p_option = 'U' THEN
        IF NOT EXISTS (SELECT 1 FROM position_template pt WHERE pt.id = p_id AND pt.active) THEN
            RETURN QUERY SELECT 'Template not found.'::varchar, 40401, NULL::smallint,
                                NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        UPDATE position_template pt
           SET name       = COALESCE(p_name, pt.name),
               updated_at = now(),
               updated_by = p_actor_id
         WHERE pt.id = p_id;

        RETURN QUERY SELECT 'Template updated.'::varchar, NULL::integer, p_id,
                            NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001, NULL::smallint,
                            NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
    END IF;
END;
$$;

-- The competencies of a template, in catalogue order. Retired ones are hidden but their
-- membership row survives, so reactivating a competency brings it back to every template.
CREATE OR REPLACE FUNCTION fn_position_template_competency_list(p_template_id smallint)
RETURNS TABLE (
    competency_id smallint,
    number        smallint,
    name          varchar,
    category_name varchar,
    active        boolean
)
LANGUAGE sql
AS $$
    SELECT c.id, c.number, c.name, cc.name, c.active
    FROM position_template_competency ptc
    JOIN competency c ON c.id = ptc.competency_id
    JOIN competency_category cc ON cc.id = c.category_id
    WHERE ptc.position_template_id = p_template_id AND c.active
    ORDER BY c.number;
$$;

-- Replaces the whole set in one transaction: a partial update would leave a template in a state
-- nobody asked for if the caller's second request never arrived.
CREATE OR REPLACE FUNCTION fn_position_template_set_competencies(
    p_template_id    smallint,
    p_competency_ids smallint[],
    p_actor_id       integer DEFAULT NULL
)
RETURNS TABLE (message varchar, code integer, competency_count bigint)
LANGUAGE plpgsql
AS $$
DECLARE
    v_unknown smallint;
    v_total   bigint;
BEGIN
    -- FOR UPDATE serialises concurrent edits. Without it, the second transaction cannot see
    -- the rows the first inserted, so it deletes nothing and the result is the union of both
    -- lists: a template no administrator asked for, reported as success.
    PERFORM 1 FROM position_template pt
     WHERE pt.id = p_template_id AND pt.active
       FOR UPDATE;

    IF NOT FOUND THEN
        RETURN QUERY SELECT 'Template not found.'::varchar, 40401, NULL::bigint;
        RETURN;
    END IF;

    -- Reject the whole list if any entry is unknown or retired, rather than silently dropping it.
    SELECT x INTO v_unknown
      FROM unnest(COALESCE(p_competency_ids, '{}')) AS x
     WHERE NOT EXISTS (SELECT 1 FROM competency c WHERE c.id = x AND c.active)
     LIMIT 1;

    IF v_unknown IS NOT NULL THEN
        RETURN QUERY SELECT 'The list contains an unknown or inactive competency.'::varchar,
                            40401, NULL::bigint;
        RETURN;
    END IF;

    DELETE FROM position_template_competency WHERE position_template_id = p_template_id;

    INSERT INTO position_template_competency (position_template_id, competency_id)
    SELECT p_template_id, x FROM unnest(COALESCE(p_competency_ids, '{}')) AS x
    ON CONFLICT DO NOTHING;   -- a repeated id in the payload is not an error, just a set

    UPDATE position_template SET updated_at = now(), updated_by = p_actor_id
     WHERE id = p_template_id;

    SELECT count(*) INTO v_total
      FROM position_template_competency WHERE position_template_id = p_template_id;

    RETURN QUERY SELECT 'Template competencies updated.'::varchar, NULL::integer, v_total;
END;
$$;

-- ---------------------------------------------------------------- read-only catalogues
-- One call for everything the recruiter's forms need to render. These lists are tiny and change
-- rarely, so the frontend caches them instead of asking per screen.
CREATE OR REPLACE FUNCTION fn_catalog_list(p_catalog varchar)
RETURNS TABLE (code varchar, name varchar, extra varchar, sort_order smallint)
LANGUAGE plpgsql
AS $$
BEGIN
    IF p_catalog = 'LEAVING_REASON' THEN
        RETURN QUERY
            SELECT lr.code::varchar, lr.label, NULL::varchar, NULL::smallint
            FROM leaving_reason lr WHERE lr.active ORDER BY lr.code;

    ELSIF p_catalog = 'SUPERVISOR_RATING' THEN
        RETURN QUERY
            SELECT sr.code::varchar, sr.label, sr.color_hex::varchar, sr.sort_order
            FROM supervisor_rating sr WHERE sr.active ORDER BY sr.sort_order;

    ELSIF p_catalog = 'EDUCATION_LEVEL' THEN
        RETURN QUERY
            SELECT el.id::varchar, el.name, el.required::varchar, el.sort_order
            FROM education_level el WHERE el.active ORDER BY el.sort_order;

    ELSIF p_catalog = 'APPLICATION_STATUS' THEN
        RETURN QUERY
            SELECT s.code, s.name, NULL::varchar, s.sort_order
            FROM application_status s WHERE s.active ORDER BY s.sort_order;

    ELSIF p_catalog = 'COMPETENCY_CATEGORY' THEN
        RETURN QUERY
            SELECT cc.name, cc.name, NULL::varchar, cc.sort_order
            FROM competency_category cc WHERE cc.active ORDER BY cc.sort_order;

    ELSIF p_catalog = 'TRAINABILITY' THEN
        RETURN QUERY
            SELECT t.code, t.name, NULL::varchar, t.sort_order
            FROM trainability t WHERE t.active ORDER BY t.sort_order;

    ELSIF p_catalog = 'FLAG_TYPE' THEN
        RETURN QUERY
            SELECT f.code, f.name, NULL::varchar, NULL::smallint
            FROM flag_type f WHERE f.active ORDER BY f.code;

    ELSIF p_catalog = 'UNIVERSITY' THEN
        RETURN QUERY
            SELECT u.id::varchar, u.name, NULL::varchar, NULL::smallint
            FROM university u WHERE u.active ORDER BY u.name;

    ELSIF p_catalog = 'EDUCATION_STATUS' THEN
        RETURN QUERY
            SELECT es.id::varchar, es.name, es.needs_term::varchar, es.sort_order
            FROM education_status es WHERE es.active ORDER BY es.sort_order;

    ELSIF p_catalog = 'VACANCY_CLOSE_REASON' THEN
        RETURN QUERY
            SELECT vcr.id::varchar, vcr.name, vcr.requires_salary::varchar, vcr.sort_order
            FROM vacancy_close_reason vcr WHERE vcr.active ORDER BY vcr.sort_order;
    END IF;
END;
$$;

-- Valid statuses per education level (source of truth for level dropdown)
CREATE OR REPLACE FUNCTION fn_education_level_status_list(p_level_id smallint DEFAULT NULL)
RETURNS TABLE (
    education_level_id  smallint,
    education_status_id smallint,
    status_name         varchar,
    needs_term          boolean,
    sort_order          smallint
)
LANGUAGE sql
AS $$
    SELECT els.education_level_id, es.id, es.name, es.needs_term, es.sort_order
    FROM education_level_status els
    JOIN education_status es ON es.id = els.education_status_id
    JOIN education_level el ON el.id = els.education_level_id
    WHERE es.active AND el.active
      AND (p_level_id IS NULL OR els.education_level_id = p_level_id)
    ORDER BY els.education_level_id, es.sort_order;
$$;
