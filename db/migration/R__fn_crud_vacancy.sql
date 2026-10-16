-- R__fn_crud_vacancy.sql
-- Vacancies, the competencies each one evaluates, and its culture questions.
--
-- option: C create | R list | I get by id | U update | D deactivate | O close/reopen
--
-- Error codes returned (registry: Helpers/ErrorCode.cs):
--   40001  invalid payload (missing field, unknown client/template/recruiter)
--   40401  not found, or a competency in the list is unknown or inactive
--   42201  business rule (empty competency set, editing a vacancy with submitted applications,
--          closing rules, a competency that already carries a score, culture questions already
--          answered)
--   42202  the vacancy is closed; what it evaluates no longer changes
--
-- Creating a vacancy takes its competencies from p_competency_ids, chosen by the recruiter. The
-- template is optional since V022: when the list is absent and a template is given, its
-- competencies are copied as before. Either way, from then on the vacancy is independent:
-- editing a template must never rewrite an evaluation already under way.
--
-- Salary range (p_salary_min/p_salary_max) is required at creation and immutable afterwards —
-- the same treatment as the template. Closing (option O, p_open = false) takes a close reason
-- and, only when the reason's catalogue row says requires_salary, a final salary; reopening
-- clears both. Neither field is ever exposed to a candidate or a hiring company: this stays
-- behind VACANCY_READ, and fn_form_my_applications / fn_snapshot never select these columns.

-- p_only_open era un booleano de dos estados: filtrar a abiertas, o no filtrar. No podía expresar
-- "solo cerradas", así que la pestaña Cerradas de la interfaz devolvía todo. Se reemplaza por
-- p_open, que ya existía, con los tres estados que el filtro necesita: NULL todas, true abiertas,
-- false cerradas. Que su significado dependa del option es el idioma de estas funciones.
--
-- El DROP no es decorativo: quitar un parámetro cambia la firma y CREATE OR REPLACE no puede
-- hacerlo. Contra la base de los tests, que Testcontainers levanta nueva, la función se crea por
-- primera vez y nada falla; contra una base que ya existe, Flyway aborta el despliegue.
DROP FUNCTION IF EXISTS fn_crud_vacancy(
    char, integer, integer, varchar, smallint, integer, boolean, boolean, integer, integer, integer);
DROP FUNCTION IF EXISTS fn_crud_vacancy(
    char, integer, integer, varchar, smallint, integer, boolean, integer, integer, integer);
-- La firma anterior a p_competency_ids (V022): agregar un parámetro también la cambia.
DROP FUNCTION IF EXISTS fn_crud_vacancy(
    char, integer, integer, varchar, smallint, integer, boolean, integer, integer, integer,
    numeric, numeric, smallint, numeric);

CREATE OR REPLACE FUNCTION fn_crud_vacancy(
    p_option               char(1),
    p_id                   integer       DEFAULT NULL,
    p_client_id            integer       DEFAULT NULL,
    p_position_name        varchar(200)  DEFAULT NULL,
    p_position_template_id smallint      DEFAULT NULL,
    p_recruiter_id         integer       DEFAULT NULL,
    p_open                 boolean       DEFAULT NULL,
    p_page                 integer       DEFAULT 1,
    p_page_size            integer       DEFAULT 20,
    p_actor_id             integer       DEFAULT NULL,
    p_salary_min           numeric(12,2) DEFAULT NULL,
    p_salary_max           numeric(12,2) DEFAULT NULL,
    p_close_reason_id      smallint      DEFAULT NULL,
    p_final_salary         numeric(12,2) DEFAULT NULL,
    p_competency_ids       smallint[]    DEFAULT NULL
)
RETURNS TABLE (
    message              varchar,
    code                 integer,
    id                   integer,
    client_id            integer,
    client_name          varchar,
    position_name        varchar,
    position_template_id smallint,
    template_name        varchar,
    recruiter_id         integer,
    recruiter_name       varchar,
    competency_count     bigint,
    application_count    bigint,
    open                 boolean,
    active               boolean,
    created_at           timestamptz,
    client_active        boolean,
    salary_min           numeric(12,2),
    salary_max           numeric(12,2),
    close_reason_id      smallint,
    close_reason_name    varchar,
    final_salary         numeric(12,2),
    total_count          bigint
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_new_id            integer;
    v_copied            bigint;
    v_submitted         bigint;
    v_offset            integer;
    v_requires_salary   boolean;
BEGIN
    IF p_option = 'C' THEN
      BEGIN
        -- Las competencias salen de la lista o, si no viene, de la plantilla. Sin ninguna de
        -- las dos no hay contra qué evaluar.
        IF p_client_id IS NULL OR p_position_name IS NULL OR p_recruiter_id IS NULL
           OR p_salary_min IS NULL OR p_salary_max IS NULL
           OR (COALESCE(array_length(p_competency_ids, 1), 0) = 0
               AND p_position_template_id IS NULL) THEN
            RETURN QUERY SELECT 'Required fields are missing.'::varchar, 40001, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        IF p_salary_min < 0 OR p_salary_max < p_salary_min THEN
            RETURN QUERY SELECT 'The salary range is invalid.'::varchar, 40001, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        IF NOT EXISTS (SELECT 1 FROM client c WHERE c.id = p_client_id AND c.active) THEN
            RETURN QUERY SELECT 'Unknown client.'::varchar, 40001, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        IF p_position_template_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM position_template pt
             WHERE pt.id = p_position_template_id AND pt.active) THEN
            RETURN QUERY SELECT 'Unknown position template.'::varchar, 40001, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        -- The vacancy owner must be internal staff; a candidate id here would be nonsense.
        IF NOT EXISTS (SELECT 1 FROM app_user u JOIN role r ON r.id = u.role_id
                        WHERE u.id = p_recruiter_id AND u.active
                          AND r.code IN ('ADMIN', 'RECRUITER')) THEN
            RETURN QUERY SELECT 'Unknown recruiter.'::varchar, 40001, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        -- Mismas guardas que fn_vacancy_set_competencies, con sus mismos códigos: la lista que
        -- llega al crear es la misma que después se edita en el detalle de la vacante.
        IF COALESCE(array_length(p_competency_ids, 1), 0) > 0 THEN
            -- Un elemento NULL haría que el NOT EXISTS de abajo no compare nada.
            IF array_position(p_competency_ids, NULL) IS NOT NULL THEN
                RETURN QUERY SELECT 'The list contains an empty entry.'::varchar, 40001,
                    NULL::integer,
                    NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                    NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                    NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                    NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
                RETURN;
            END IF;

            IF EXISTS (SELECT 1 FROM unnest(p_competency_ids) AS x
                        WHERE NOT EXISTS (SELECT 1 FROM competency c WHERE c.id = x AND c.active))
            THEN
                RETURN QUERY SELECT
                    'The list contains an unknown or inactive competency.'::varchar, 40401,
                    NULL::integer,
                    NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                    NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                    NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                    NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
                RETURN;
            END IF;
        END IF;

        INSERT INTO vacancy (
            client_id, position_name, position_template_id, recruiter_id, created_by,
            salary_min, salary_max
        )
        VALUES (
            p_client_id, btrim(p_position_name), p_position_template_id, p_recruiter_id, p_actor_id,
            p_salary_min, p_salary_max
        )
        RETURNING vacancy.id INTO v_new_id;

        IF COALESCE(array_length(p_competency_ids, 1), 0) > 0 THEN
            -- DISTINCT: una lista con repetidos no debe chocar con la PK.
            INSERT INTO vacancy_competency (vacancy_id, competency_id)
            SELECT DISTINCT v_new_id, x FROM unnest(p_competency_ids) AS x;
        ELSE
            -- Snapshot of the template at this instant. Later template edits do not reach here.
            INSERT INTO vacancy_competency (vacancy_id, competency_id)
            SELECT v_new_id, ptc.competency_id
              FROM position_template_competency ptc
              JOIN competency c ON c.id = ptc.competency_id
             WHERE ptc.position_template_id = p_position_template_id AND c.active;
        END IF;

        -- Counted from what was actually copied, not from a prior SELECT: between a pre-count
        -- and the copy the template could be emptied, producing the very vacancy with zero
        -- competencies that the rest of the system forbids.
        GET DIAGNOSTICS v_copied = ROW_COUNT;

        IF v_copied = 0 THEN
            -- Raising rolls back the vacancy inserted above, since the whole function call is
            -- one transaction.
            RAISE EXCEPTION 'EMPTY_TEMPLATE' USING ERRCODE = 'raise_exception';
        END IF;

        RETURN QUERY SELECT 'Vacancy created.'::varchar, NULL::integer, v_new_id,
            NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
            NULL::integer, NULL::varchar, v_copied, NULL::bigint,
            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
      EXCEPTION WHEN raise_exception THEN
        RETURN QUERY SELECT
            'That template has no active competencies yet.'::varchar, 42201, NULL::integer,
            NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
            NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
      END;

    ELSIF p_option = 'I' THEN
        -- The client is joined without filtering on active: a closed process under a retired
        -- client still has history worth reading. client_active tells the UI to label it.
        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, v.id, v.client_id, c.name, v.position_name,
                   v.position_template_id, pt.name, v.recruiter_id, u.full_name,
                   (SELECT count(*) FROM vacancy_competency vc WHERE vc.vacancy_id = v.id),
                   (SELECT count(*) FROM application a WHERE a.vacancy_id = v.id AND a.active),
                   v.open, v.active, v.created_at, c.active,
                   v.salary_min, v.salary_max, v.close_reason_id, vcr.name, v.final_salary,
                   NULL::bigint
            FROM vacancy v
            JOIN client c ON c.id = v.client_id
            LEFT JOIN position_template pt ON pt.id = v.position_template_id
            JOIN app_user u ON u.id = v.recruiter_id
            LEFT JOIN vacancy_close_reason vcr ON vcr.id = v.close_reason_id
            WHERE v.active AND v.id = p_id;

    ELSIF p_option = 'R' THEN
        v_offset := GREATEST(COALESCE(p_page, 1) - 1, 0)
                    * LEAST(GREATEST(COALESCE(p_page_size, 20), 1), 100);

        RETURN QUERY
            SELECT NULL::varchar, NULL::integer, v.id, v.client_id, c.name, v.position_name,
                   v.position_template_id, pt.name, v.recruiter_id, u.full_name,
                   (SELECT count(*) FROM vacancy_competency vc WHERE vc.vacancy_id = v.id),
                   (SELECT count(*) FROM application a WHERE a.vacancy_id = v.id AND a.active),
                   v.open, v.active, v.created_at, c.active,
                   v.salary_min, v.salary_max, v.close_reason_id, vcr.name, v.final_salary,
                   count(*) OVER ()
            FROM vacancy v
            JOIN client c ON c.id = v.client_id
            LEFT JOIN position_template pt ON pt.id = v.position_template_id
            JOIN app_user u ON u.id = v.recruiter_id
            LEFT JOIN vacancy_close_reason vcr ON vcr.id = v.close_reason_id
            WHERE v.active
              AND (p_open IS NULL OR v.open = p_open)
              AND (p_client_id IS NULL OR v.client_id = p_client_id)
              AND (p_recruiter_id IS NULL OR v.recruiter_id = p_recruiter_id)
            ORDER BY v.created_at DESC
            OFFSET v_offset
            LIMIT LEAST(GREATEST(COALESCE(p_page_size, 20), 1), 100);

    ELSIF p_option = 'U' THEN
        IF NOT EXISTS (SELECT 1 FROM vacancy v WHERE v.id = p_id AND v.active) THEN
            RETURN QUERY SELECT 'Vacancy not found.'::varchar, 40401, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        IF p_recruiter_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM app_user u JOIN role r ON r.id = u.role_id
             WHERE u.id = p_recruiter_id AND u.active AND r.code IN ('ADMIN', 'RECRUITER'))
        THEN
            RETURN QUERY SELECT 'Unknown recruiter.'::varchar, 40001, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        -- The template is not editable after creation: the competencies were already copied,
        -- so changing it would say one thing and evaluate another.
        UPDATE vacancy v
           SET position_name = COALESCE(btrim(p_position_name), v.position_name),
               recruiter_id  = COALESCE(p_recruiter_id, v.recruiter_id),
               updated_at    = now(),
               updated_by    = p_actor_id
         WHERE v.id = p_id;

        RETURN QUERY SELECT 'Vacancy updated.'::varchar, NULL::integer, p_id,
            NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
            NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;

    ELSIF p_option = 'O' THEN
        IF NOT EXISTS (SELECT 1 FROM vacancy v WHERE v.id = p_id AND v.active) THEN
            RETURN QUERY SELECT 'Vacancy not found.'::varchar, 40401, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        IF p_open AND NOT EXISTS (
            SELECT 1 FROM vacancy v JOIN client c ON c.id = v.client_id
             WHERE v.id = p_id AND c.active)
        THEN
            RETURN QUERY SELECT 'That client is no longer active.'::varchar, 42201, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        IF p_open THEN
            -- Reopening clears the closing act entirely: a process that goes back on the market
            -- has neither a reason nor a salary yet, and closing it again asks for both fresh.
            UPDATE vacancy v
               SET open = true, close_reason_id = NULL, final_salary = NULL,
                   updated_at = now(), updated_by = p_actor_id
             WHERE v.id = p_id;
        ELSE
            IF p_close_reason_id IS NULL THEN
                RETURN QUERY SELECT 'A close reason is required.'::varchar, 40001, NULL::integer,
                    NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                    NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                    NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                    NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
                RETURN;
            END IF;

            SELECT vcr.requires_salary INTO v_requires_salary
              FROM vacancy_close_reason vcr
             WHERE vcr.id = p_close_reason_id AND vcr.active;

            IF v_requires_salary IS NULL THEN
                RETURN QUERY SELECT 'Unknown close reason.'::varchar, 40001, NULL::integer,
                    NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                    NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                    NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                    NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
                RETURN;
            END IF;

            IF v_requires_salary AND (p_final_salary IS NULL OR p_final_salary <= 0) THEN
                RETURN QUERY SELECT
                    'A final salary is required for that close reason.'::varchar, 40001, NULL::integer,
                    NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                    NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                    NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                    NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
                RETURN;
            END IF;

            IF NOT v_requires_salary AND p_final_salary IS NOT NULL THEN
                RETURN QUERY SELECT
                    'That close reason does not take a final salary.'::varchar, 40001, NULL::integer,
                    NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                    NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                    NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                    NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
                RETURN;
            END IF;

            UPDATE vacancy v
               SET open = false, close_reason_id = p_close_reason_id, final_salary = p_final_salary,
                   updated_at = now(), updated_by = p_actor_id
             WHERE v.id = p_id;
        END IF;

        RETURN QUERY SELECT 'Vacancy updated.'::varchar, NULL::integer, p_id,
            NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
            NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;

    ELSIF p_option = 'D' THEN
        IF NOT EXISTS (SELECT 1 FROM vacancy v WHERE v.id = p_id AND v.active) THEN
            RETURN QUERY SELECT 'Vacancy not found.'::varchar, 40401, NULL::integer,
                NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
                NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        -- Applications are the candidates' own work; retiring the vacancy under them would
        -- orphan an evaluation in progress.
        SELECT count(*) INTO v_submitted
          FROM application a WHERE a.vacancy_id = p_id AND a.active;

        IF v_submitted > 0 THEN
            RETURN QUERY SELECT
                ('This vacancy already has ' || v_submitted || ' application(s); close it instead.')::varchar,
                42201, NULL::integer, NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint,
                NULL::varchar, NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
                NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
            RETURN;
        END IF;

        UPDATE vacancy v
           SET active = false, open = false, updated_at = now(), updated_by = p_actor_id
         WHERE v.id = p_id;

        RETURN QUERY SELECT 'Vacancy deactivated.'::varchar, NULL::integer, p_id,
            NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
            NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;

    ELSE
        RETURN QUERY SELECT 'Invalid option.'::varchar, 40001, NULL::integer,
            NULL::integer, NULL::varchar, NULL::varchar, NULL::smallint, NULL::varchar,
            NULL::integer, NULL::varchar, NULL::bigint, NULL::bigint,
            NULL::boolean, NULL::boolean, NULL::timestamptz, NULL::boolean,
                NULL::numeric, NULL::numeric, NULL::smallint, NULL::varchar, NULL::numeric, NULL::bigint;
    END IF;
END;
$$;

-- ---------------------------------------------------------------- vacancy competencies
CREATE OR REPLACE FUNCTION fn_vacancy_competency_list(p_vacancy_id integer)
RETURNS TABLE (
    competency_id smallint,
    number        smallint,
    name          varchar,
    category_name varchar,
    scored        boolean
)
LANGUAGE sql
AS $$
    -- `scored` tells the UI which rows can no longer be removed without losing an evaluation.
    SELECT c.id, c.number, c.name, cc.name,
           EXISTS (SELECT 1 FROM application_competency_score s
                    WHERE s.vacancy_id = p_vacancy_id AND s.competency_id = c.id)
    FROM vacancy_competency vc
    JOIN competency c ON c.id = vc.competency_id
    JOIN competency_category cc ON cc.id = c.category_id
    WHERE vc.vacancy_id = p_vacancy_id
    ORDER BY c.number;
$$;

-- Replaces the whole set, like the template equivalent. No count limit: the Executive profile
-- is 29 and the business explicitly refused a cap.
CREATE OR REPLACE FUNCTION fn_vacancy_set_competencies(
    p_vacancy_id     integer,
    p_competency_ids smallint[],
    p_actor_id       integer DEFAULT NULL
)
RETURNS TABLE (message varchar, code integer, competency_count bigint)
LANGUAGE plpgsql
AS $$
DECLARE
    v_unknown smallint;
    v_scored  smallint;
    v_total   bigint;
BEGIN
    -- Serialises concurrent edits; without it two PUTs merge into a set nobody chose.
    PERFORM 1 FROM vacancy v WHERE v.id = p_vacancy_id AND v.active FOR UPDATE;

    IF NOT FOUND THEN
        RETURN QUERY SELECT 'Vacancy not found.'::varchar, 40401, NULL::bigint;
        RETURN;
    END IF;

    -- Changing what a closed process evaluates would move the goalposts after the Snapshot was
    -- delivered to the client. Adding competencies used to pass without objection: only the
    -- already-scored ones were protected, and only from removal.
    IF NOT EXISTS (SELECT 1 FROM vacancy v WHERE v.id = p_vacancy_id AND v.open) THEN
        RETURN QUERY SELECT 'That vacancy is closed.'::varchar, 42202, NULL::bigint;
        RETURN;
    END IF;

    IF COALESCE(array_length(p_competency_ids, 1), 0) = 0 THEN
        RETURN QUERY SELECT 'A vacancy must evaluate at least one competency.'::varchar,
                            42201, NULL::bigint;
        RETURN;
    END IF;

    -- A NULL element would make every `<> ALL` below evaluate to NULL, so the guards would
    -- pass without ever comparing anything.
    IF array_position(p_competency_ids, NULL) IS NOT NULL THEN
        RETURN QUERY SELECT 'The list contains an empty entry.'::varchar, 40001, NULL::bigint;
        RETURN;
    END IF;

    SELECT x INTO v_unknown
      FROM unnest(p_competency_ids) AS x
     WHERE NOT EXISTS (SELECT 1 FROM competency c WHERE c.id = x AND c.active)
     LIMIT 1;

    IF v_unknown IS NOT NULL THEN
        RETURN QUERY SELECT 'The list contains an unknown or inactive competency.'::varchar,
                            40401, NULL::bigint;
        RETURN;
    END IF;

    -- Dropping a competency that already carries a score would delete an evaluation the
    -- recruiter recorded. Removing it has to be deliberate, so it is refused here.
    SELECT s.competency_id INTO v_scored
      FROM application_competency_score s
     WHERE s.vacancy_id = p_vacancy_id
       AND s.competency_id <> ALL (p_competency_ids)
     LIMIT 1;

    IF v_scored IS NOT NULL THEN
        RETURN QUERY SELECT
            'A competency that has already been scored cannot be removed from the vacancy.'::varchar,
            42201, NULL::bigint;
        RETURN;
    END IF;

    -- Delta, not wipe-and-refill. The FK from application_competency_score is not deferrable,
    -- so deleting a row that the new set keeps still trips referential integrity mid-statement.
    -- The delta also makes a repeated PUT genuinely idempotent instead of index churn.
    DELETE FROM vacancy_competency vc
     WHERE vc.vacancy_id = p_vacancy_id
       AND vc.competency_id <> ALL (p_competency_ids);

    INSERT INTO vacancy_competency (vacancy_id, competency_id)
    SELECT DISTINCT p_vacancy_id, x FROM unnest(p_competency_ids) AS x
    ON CONFLICT DO NOTHING;

    UPDATE vacancy SET updated_at = now(), updated_by = p_actor_id WHERE id = p_vacancy_id;

    SELECT count(*) INTO v_total FROM vacancy_competency WHERE vacancy_id = p_vacancy_id;

    RETURN QUERY SELECT 'Vacancy competencies updated.'::varchar, NULL::integer, v_total;
END;
$$;

-- ---------------------------------------------------------------- culture questions
DROP FUNCTION IF EXISTS fn_vacancy_culture_question_list(integer);

CREATE OR REPLACE FUNCTION fn_vacancy_culture_question_list(p_vacancy_id integer)
RETURNS TABLE (id integer, question_text text, sort_order smallint, frozen boolean)
LANGUAGE sql
AS $$
    SELECT q.id, q.question_text, q.sort_order,
           EXISTS (
               SELECT 1 FROM application_culture_answer a
               WHERE a.vacancy_id = p_vacancy_id
           ) AS frozen
    FROM vacancy_culture_question q
    WHERE q.vacancy_id = p_vacancy_id AND q.active
    ORDER BY q.sort_order;
$$;

-- Up to three, replaced as a set. The cap is a business rule from the Snapshot layout.
CREATE OR REPLACE FUNCTION fn_vacancy_set_culture_questions(
    p_vacancy_id integer,
    p_questions  text[],
    p_actor_id   integer DEFAULT NULL
)
RETURNS TABLE (message varchar, code integer, question_count bigint)
LANGUAGE plpgsql
AS $$
DECLARE
    v_count  integer;
    v_answer bigint;
    v_total  bigint;
BEGIN
    PERFORM 1 FROM vacancy v WHERE v.id = p_vacancy_id AND v.active FOR UPDATE;

    IF NOT FOUND THEN
        RETURN QUERY SELECT 'Vacancy not found.'::varchar, 40401, NULL::bigint;
        RETURN;
    END IF;

    IF NOT EXISTS (SELECT 1 FROM vacancy v WHERE v.id = p_vacancy_id AND v.open) THEN
        RETURN QUERY SELECT 'That vacancy is closed.'::varchar, 42202, NULL::bigint;
        RETURN;
    END IF;

    v_count := COALESCE(array_length(p_questions, 1), 0);

    IF EXISTS (SELECT 1 FROM unnest(COALESCE(p_questions, '{}')) AS q
                WHERE q IS NULL OR btrim(q) = '' OR length(q) > 500) THEN
        RETURN QUERY SELECT 'Each question must be non-empty and at most 500 characters.'::varchar,
                            40001, NULL::bigint;
        RETURN;
    END IF;

    IF v_count > 3 THEN
        RETURN QUERY SELECT 'A vacancy takes at most three culture questions.'::varchar,
                            42201, NULL::bigint;
        RETURN;
    END IF;

    -- Answers reference these rows, so once a candidate replied the question stays.
    SELECT count(*) INTO v_answer
      FROM application_culture_answer a
     WHERE a.vacancy_id = p_vacancy_id;

    IF v_answer > 0 THEN
        RETURN QUERY SELECT
            'Culture questions can no longer change: they already have answers.'::varchar,
            42201, NULL::bigint;
        RETURN;
    END IF;

    -- Safe to delete outright: the guard above proved no answer references them.
    DELETE FROM vacancy_culture_question WHERE vacancy_id = p_vacancy_id;

    INSERT INTO vacancy_culture_question (vacancy_id, question_text, sort_order)
    SELECT p_vacancy_id, btrim(q.text), q.ordinality::smallint
      FROM unnest(COALESCE(p_questions, '{}')) WITH ORDINALITY AS q(text, ordinality);

    UPDATE vacancy SET updated_at = now(), updated_by = p_actor_id WHERE id = p_vacancy_id;

    SELECT count(*) INTO v_total
      FROM vacancy_culture_question WHERE vacancy_id = p_vacancy_id AND active;

    RETURN QUERY SELECT 'Culture questions updated.'::varchar, NULL::integer, v_total;
END;
$$;
