-- R__fn_crud_competency.sql
-- CRUD for the competency catalogue and its question bank. Repeatable: safe to re-run.
--
-- option: C create | R list | I get by id | U update | D deactivate | A reactivate
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload (required argument missing / unknown category or trainability)
--   40401  not found
--   40901  duplicate competency number
--   42201  business rule (renumbering an already-scored competency, retiring one still in use)
--
-- Nothing here is ever deleted physically: past evaluations point at these rows, and template
-- membership survives a deactivation so that reactivating restores the configuration intact.

CREATE OR REPLACE FUNCTION fn_crud_competency(
    p_option           char(1),
    p_id               smallint     DEFAULT NULL,
    p_number           smallint     DEFAULT NULL,
    p_name             varchar(120) DEFAULT NULL,
    p_definition       text         DEFAULT NULL,
    p_category_name    varchar(50)  DEFAULT NULL,
    p_trainability     varchar(20)  DEFAULT NULL,
    p_include_inactive boolean      DEFAULT false,
    p_actor_id         integer      DEFAULT NULL
)
RETURNS TABLE (
    message           varchar,
    code              integer,
    id                smallint,
    number            smallint,
    name              varchar,
    definition        text,
    category_id       smallint,
    category_name     varchar,
    trainability_code varchar,
    trainability_name varchar,
    question_count    bigint,
    active            boolean
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_category_id     smallint;
    v_trainability_id smallint;
    v_new_id          smallint;
    v_current_number  smallint;
    v_score_count     bigint;
    v_open_vacancies  bigint;
BEGIN
    IF p_option IN ('C', 'U') AND p_category_name IS NOT NULL THEN
        SELECT c.id INTO v_category_id
          FROM competency_category c WHERE c.name = p_category_name AND c.active;

        IF v_category_id IS NULL THEN
            RETURN QUERY SELECT 'Unknown category.'::varchar, 40001, NULL::smallint, NULL::smallint,
                                NULL::varchar, NULL::text, NULL::smallint, NULL::varchar,
                                NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;
    END IF;

    IF p_option IN ('C', 'U') AND p_trainability IS NOT NULL THEN
        SELECT t.id INTO v_trainability_id
          FROM trainability t WHERE t.code = p_trainability AND t.active;

        IF v_trainability_id IS NULL THEN
            RETURN QUERY SELECT 'Unknown trainability.'::varchar, 40001, NULL::smallint, NULL::smallint,
                                NULL::varchar, NULL::text, NULL::smallint, NULL::varchar,
                                NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;
    END IF;

    IF p_option = 'C' THEN
        IF p_number IS NULL OR p_name IS NULL OR p_definition IS NULL OR p_category_name IS NULL THEN
            RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001, NULL::smallint,
                                NULL::smallint, NULL::varchar, NULL::text, NULL::smallint,
                                NULL::varchar, NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        IF EXISTS (SELECT 1 FROM competency c WHERE c.number = p_number) THEN
            RETURN QUERY SELECT 'That competency number is already taken.'::varchar, 40901,
                                NULL::smallint, NULL::smallint, NULL::varchar, NULL::text,
                                NULL::smallint, NULL::varchar, NULL::varchar, NULL::varchar,
                                NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        INSERT INTO competency (number, name, definition, category_id, trainability_id, created_by)
        VALUES (p_number, p_name, p_definition, v_category_id, v_trainability_id, p_actor_id)
        RETURNING competency.id INTO v_new_id;

        RETURN QUERY SELECT 'Competency created.'::varchar, NULL::integer, v_new_id, NULL::smallint,
                            NULL::varchar, NULL::text, NULL::smallint, NULL::varchar,
                            NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;

    ELSIF p_option = 'R' THEN
        -- question_count is derived here rather than stored (3NF); the UI needs it to show
        -- which competencies still lack their question set.
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, c.id, c.number, c.name, c.definition,
                   c.category_id, cc.name, t.code, t.name,
                   (SELECT count(*) FROM competency_question q
                     WHERE q.competency_id = c.id AND q.active),
                   c.active
            FROM competency c
            JOIN competency_category cc ON cc.id = c.category_id
            LEFT JOIN trainability t ON t.id = c.trainability_id
            WHERE (c.active OR p_include_inactive)
            ORDER BY c.number;

    ELSIF p_option = 'I' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, c.id, c.number, c.name, c.definition,
                   c.category_id, cc.name, t.code, t.name,
                   (SELECT count(*) FROM competency_question q
                     WHERE q.competency_id = c.id AND q.active),
                   c.active
            FROM competency c
            JOIN competency_category cc ON cc.id = c.category_id
            LEFT JOIN trainability t ON t.id = c.trainability_id
            WHERE c.id = p_id;

    ELSIF p_option = 'U' THEN
        -- Editing a retired competency is almost always a mistake: it is invisible in the
        -- default listing, so the change would land somewhere nobody is looking.
        SELECT c.number INTO v_current_number
          FROM competency c WHERE c.id = p_id AND c.active;

        IF NOT FOUND THEN
            RETURN QUERY SELECT 'Competency not found.'::varchar, 40401, NULL::smallint,
                                NULL::smallint, NULL::varchar, NULL::text, NULL::smallint,
                                NULL::varchar, NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        IF p_number IS NOT NULL AND p_number <> v_current_number THEN
            IF EXISTS (SELECT 1 FROM competency c WHERE c.number = p_number AND c.id <> p_id) THEN
                RETURN QUERY SELECT 'That competency number is already taken.'::varchar, 40901,
                                    NULL::smallint, NULL::smallint, NULL::varchar, NULL::text,
                                    NULL::smallint, NULL::varchar, NULL::varchar, NULL::varchar,
                                    NULL::bigint, NULL::boolean;
                RETURN;
            END IF;

            -- The number is the identifier Assertive uses in its own files and past reports.
            -- Changing it once scores exist relabels that history retroactively.
            SELECT count(*) INTO v_score_count
              FROM application_competency_score s WHERE s.competency_id = p_id;

            IF v_score_count > 0 THEN
                RETURN QUERY SELECT
                    'This competency has already been scored; its number can no longer change.'::varchar,
                    42201, NULL::smallint, NULL::smallint, NULL::varchar, NULL::text, NULL::smallint,
                    NULL::varchar, NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
                RETURN;
            END IF;
        END IF;

        UPDATE competency c
           SET number          = COALESCE(p_number, c.number),
               name            = COALESCE(p_name, c.name),
               definition      = COALESCE(p_definition, c.definition),
               category_id     = COALESCE(v_category_id, c.category_id),
               trainability_id = COALESCE(v_trainability_id, c.trainability_id),
               updated_at      = now(),
               updated_by      = p_actor_id
         WHERE c.id = p_id;

        RETURN QUERY SELECT 'Competency updated.'::varchar, NULL::integer, p_id, NULL::smallint,
                            NULL::varchar, NULL::text, NULL::smallint, NULL::varchar,
                            NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;

    ELSIF p_option = 'D' THEN
        IF NOT EXISTS (SELECT 1 FROM competency c WHERE c.id = p_id AND c.active) THEN
            RETURN QUERY SELECT 'Competency not found.'::varchar, 40401, NULL::smallint,
                                NULL::smallint, NULL::varchar, NULL::text, NULL::smallint,
                                NULL::varchar, NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        -- Retiring a competency that an open vacancy still evaluates would drop it from the
        -- catalogue the evaluation form is built from, leaving that evaluation impossible to
        -- finish. Close the vacancies first.
        SELECT count(*) INTO v_open_vacancies
          FROM vacancy_competency vc
          JOIN vacancy v ON v.id = vc.vacancy_id
         WHERE vc.competency_id = p_id AND v.active AND v.open;

        IF v_open_vacancies > 0 THEN
            RETURN QUERY SELECT
                ('This competency is still evaluated by ' || v_open_vacancies
                 || ' open vacancy(ies).')::varchar,
                42201, NULL::smallint, NULL::smallint, NULL::varchar, NULL::text, NULL::smallint,
                NULL::varchar, NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        -- Logical only, and template membership is kept: reactivating must restore the
        -- configuration exactly. Inactive rows are filtered when templates are read.
        UPDATE competency c
           SET active = false, updated_at = now(), updated_by = p_actor_id
         WHERE c.id = p_id;

        RETURN QUERY SELECT 'Competency deactivated.'::varchar, NULL::integer, p_id, NULL::smallint,
                            NULL::varchar, NULL::text, NULL::smallint, NULL::varchar,
                            NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;

    ELSIF p_option = 'A' THEN
        IF NOT EXISTS (SELECT 1 FROM competency c WHERE c.id = p_id AND NOT c.active) THEN
            RETURN QUERY SELECT 'Competency not found or already active.'::varchar, 40401,
                                NULL::smallint, NULL::smallint, NULL::varchar, NULL::text,
                                NULL::smallint, NULL::varchar, NULL::varchar, NULL::varchar,
                                NULL::bigint, NULL::boolean;
            RETURN;
        END IF;

        UPDATE competency c
           SET active = true, updated_at = now(), updated_by = p_actor_id
         WHERE c.id = p_id;

        RETURN QUERY SELECT 'Competency reactivated.'::varchar, NULL::integer, p_id, NULL::smallint,
                            NULL::varchar, NULL::text, NULL::smallint, NULL::varchar,
                            NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001, NULL::smallint, NULL::smallint,
                            NULL::varchar, NULL::text, NULL::smallint, NULL::varchar,
                            NULL::varchar, NULL::varchar, NULL::bigint, NULL::boolean;
    END IF;
END;
$$;

-- ---------------------------------------------------------------- question bank
-- Error codes: 40001 invalid payload, 40401 not found
CREATE OR REPLACE FUNCTION fn_crud_competency_question(
    p_option        char(1),
    p_id            smallint DEFAULT NULL,
    p_competency_id smallint DEFAULT NULL,
    p_question_text text     DEFAULT NULL,
    p_actor_id      integer  DEFAULT NULL
)
RETURNS TABLE (
    message       varchar,
    code          integer,
    id            smallint,
    competency_id smallint,
    question_text text,
    sort_order    smallint,
    active        boolean
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_sort_order smallint;
    v_new_id     smallint;
BEGIN
    IF p_option = 'C' THEN
        IF p_competency_id IS NULL OR p_question_text IS NULL THEN
            RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001, NULL::smallint,
                                NULL::smallint, NULL::text, NULL::smallint, NULL::boolean;
            RETURN;
        END IF;

        IF NOT EXISTS (SELECT 1 FROM competency c WHERE c.id = p_competency_id AND c.active) THEN
            RETURN QUERY SELECT 'Competency not found.'::varchar, 40401, NULL::smallint,
                                NULL::smallint, NULL::text, NULL::smallint, NULL::boolean;
            RETURN;
        END IF;

        -- Appended at the end; the caller never supplies sort_order, so it cannot collide with
        -- the (competency_id, sort_order) unique constraint.
        SELECT COALESCE(max(q.sort_order), 0) + 1 INTO v_sort_order
          FROM competency_question q WHERE q.competency_id = p_competency_id;

        INSERT INTO competency_question (competency_id, question_text, sort_order, created_by)
        VALUES (p_competency_id, p_question_text, v_sort_order, p_actor_id)
        RETURNING competency_question.id INTO v_new_id;

        RETURN QUERY SELECT 'Question created.'::varchar, NULL::integer, v_new_id,
                            NULL::smallint, NULL::text, NULL::smallint, NULL::boolean;

    ELSIF p_option = 'R' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, q.id, q.competency_id, q.question_text,
                   q.sort_order, q.active
            FROM competency_question q
            WHERE q.active
              AND (p_competency_id IS NULL OR q.competency_id = p_competency_id)
            ORDER BY q.competency_id, q.sort_order;

    ELSIF p_option = 'I' THEN
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, q.id, q.competency_id, q.question_text,
                   q.sort_order, q.active
            FROM competency_question q
            WHERE q.id = p_id;

    ELSIF p_option = 'U' THEN
        IF NOT EXISTS (SELECT 1 FROM competency_question q WHERE q.id = p_id AND q.active) THEN
            RETURN QUERY SELECT 'Question not found.'::varchar, 40401, NULL::smallint,
                                NULL::smallint, NULL::text, NULL::smallint, NULL::boolean;
            RETURN;
        END IF;

        UPDATE competency_question q
           SET question_text = COALESCE(p_question_text, q.question_text),
               updated_at    = now(),
               updated_by    = p_actor_id
         WHERE q.id = p_id;

        RETURN QUERY SELECT 'Question updated.'::varchar, NULL::integer, p_id,
                            NULL::smallint, NULL::text, NULL::smallint, NULL::boolean;

    ELSIF p_option = 'D' THEN
        IF NOT EXISTS (SELECT 1 FROM competency_question q WHERE q.id = p_id AND q.active) THEN
            RETURN QUERY SELECT 'Question not found.'::varchar, 40401, NULL::smallint,
                                NULL::smallint, NULL::text, NULL::smallint, NULL::boolean;
            RETURN;
        END IF;

        -- Logical: answers already given reference this question.
        UPDATE competency_question q
           SET active = false, updated_at = now(), updated_by = p_actor_id
         WHERE q.id = p_id;

        RETURN QUERY SELECT 'Question deactivated.'::varchar, NULL::integer, p_id,
                            NULL::smallint, NULL::text, NULL::smallint, NULL::boolean;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001, NULL::smallint,
                            NULL::smallint, NULL::text, NULL::smallint, NULL::boolean;
    END IF;
END;
$$;
