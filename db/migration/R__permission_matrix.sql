-- R__permission_matrix.sql
-- Fuente de verdad del catálogo de permisos y del reparto rol → permiso.
--
-- Antes vivía en V015 + V016 como datos sembrados una sola vez: una corrección exigía otra
-- migración versionada que "arreglara" a la anterior (V016 existe por eso), y un cambio a mano
-- en la base no lo veía nadie. Acá se DECLARA el estado y el script deja la base exactamente
-- así, cada vez que corre. Ejecutarlo N veces da el mismo resultado.
--
-- Qué toca y qué no:
--   permission       upsert por code (nombre, descripción, categoría, orden, active = true).
--                    Un permiso que ya no se declare queda active = false, NO se borra: borrarlo
--                    arrastraría por ON DELETE CASCADE las excepciones de user_permission.
--   role_permission  sincronizado: se inserta lo declarado que falte y se borra lo que sobre,
--                    para TODOS los roles. Un rol sin declarar queda sin permisos.
--   user_permission  NUNCA. Las excepciones por usuario son decisiones de un administrador
--                    tomadas desde la API (fn_user_save_permissions), no datos de despliegue.
--
-- Nada en la API escribe role_permission (verificado al crear este script): la única forma de
-- cambiar el reparto de un rol es editar este archivo. Si algún día la API lo escribe, el
-- borrado de sobrantes de abajo deshará esos cambios en cada despliegue: hay que quitarlo antes.
--
-- Todo permiso nuevo y todo cambio de reparto se declara ACÁ, nunca en una migración V: esta
-- R__ corre después de todas las V en cada despliegue y desharía lo que una V agregue o quite.
--
-- Constantes en Topgrading.Api/Constants/Perm.cs. Una prueba compara ambos en los dos sentidos.
--
-- Orden Flyway: las R__ corren después de todas las V, así que las tablas de V015 ya existen.
-- Flyway re-ejecuta una R__ sólo cuando cambia su checksum; el marcador de abajo cambia en cada
-- `migrate`, así que este script corre en cada despliegue y deshace cualquier cambio manual.
-- Consecuencia: para Flyway esta R__ siempre está "pendiente". Un `flyway validate` suelto
-- fallaría por eso; necesita -ignoreMigrationPatterns='*:pending'. `migrate` no se ve afectado.
-- Ejecutado: ${flyway:timestamp}
--
-- Error codes returned: none. Pure DML. Un código de rol o de permiso mal escrito en la
-- declaración aborta la migración (RAISE), en vez de quedar ignorado en silencio.

BEGIN;

-- ---------------------------------------------------------------- declaración

CREATE TEMP TABLE tmp_permission_decl (
    code        varchar(60)  PRIMARY KEY,
    name        varchar(100) NOT NULL,
    description text,
    category    varchar(50)  NOT NULL,
    sort_order  smallint     NOT NULL
) ON COMMIT DROP;

INSERT INTO tmp_permission_decl (code, name, description, category, sort_order) VALUES
    -- Candidatos
    ('CANDIDATE_READ',            'Ver candidatos',                     'Permite buscar y ver fichas de candidatos, fotos y datos de contacto.',   'Candidatos',                1),
    ('CANDIDATE_CREATE',          'Inscribir y dar de alta candidatos', 'Permite crear candidatos y enrolarlos en vacantes o en el banco.',      'Candidatos',                2),
    ('CANDIDATE_UPDATE',          'Editar datos de contacto',           'Permite actualizar nombre y correo de candidatos.',                       'Candidatos',                3),
    ('CANDIDATE_DELETE',          'Desactivar candidatos',              'Permite dar de baja candidatos en el sistema.',                           'Candidatos',                4),

    -- Vacantes y postulaciones
    ('VACANCY_READ',              'Ver vacantes y postulaciones',       'Permite consultar vacantes, postulaciones y preguntas de cultura.',       'Vacantes y Postulaciones',  1),
    ('VACANCY_CREATE',            'Crear vacantes',                     'Permite abrir nuevos procesos de selección.',                             'Vacantes y Postulaciones',  2),
    ('VACANCY_UPDATE',            'Editar vacantes',                    'Permite modificar vacantes, competencias y preguntas de cultura.',        'Vacantes y Postulaciones',  3),
    ('VACANCY_DELETE',            'Desactivar vacantes',                'Permite dar de baja procesos creados por error.',                         'Vacantes y Postulaciones',  4),
    ('APPLICATION_READ',          'Ver detalle de postulaciones',       'Permite consultar el estado y avance de las postulaciones.',              'Vacantes y Postulaciones',  5),
    ('APPLICATION_STAGE_UPDATE',  'Avanzar etapas de postulación',      'Permite descartar candidatos o cambiar la etapa del proceso.',            'Vacantes y Postulaciones',  6),
    ('APPLICATION_ENROL',         'Inscribir candidatos en vacante',    'Permite asociar un candidato existente o nuevo a una vacante.',          'Vacantes y Postulaciones',  7),

    -- Evaluaciones e informes
    ('EVALUATION_READ',           'Ver evaluaciones Topgrading',        'Permite ver calificaciones y notas de entrevistas.',                      'Evaluaciones e Informes',   1),
    ('EVALUATION_SAVE',           'Calificar evaluaciones',             'Permite registrar notas, banderas y calificaciones de competencias.',      'Evaluaciones e Informes',   2),
    ('SNAPSHOT_READ',             'Ver y exportar 360 Talent Profile',  'Permite visualizar y generar informes Snapshot y comparativos.',         'Evaluaciones e Informes',   3),
    ('REPORT_READ',               'Ver reportes gerenciales',           'Permite consultar reportes mensuales de clientes y reclutadoras.',         'Evaluaciones e Informes',   4),

    -- Catálogos
    ('CATALOG_READ',              'Ver catálogos',                      'Permite consultar clientes, plantillas de puestos y competencias.',       'Catálogos',                 1),
    ('CLIENT_MANAGE',             'Crear y editar empresas',            'Permite dar de alta clientes y editar su información de contacto.',       'Catálogos',                 2),
    ('CATALOG_MANAGE',            'Administrar competencias y puestos', 'Permite crear/editar competencias, preguntas, plantillas de puestos y universidades.', 'Catálogos', 3),

    -- Usuarios y seguridad
    ('USER_READ',                 'Ver usuarios',                       'Permite consultar la lista de usuarios del sistema.',                     'Usuarios y Seguridad',      1),
    ('USER_MANAGE',               'Administrar usuarios',               'Permite crear usuarios, editar datos y reenviar credenciales.',           'Usuarios y Seguridad',      2),
    ('PERMISSION_MANAGE',         'Administrar permisos',               'Permite asignar y revocar permisos granulares a usuarios.',               'Usuarios y Seguridad',      3);

CREATE TEMP TABLE tmp_role_permission_decl (
    role_code       text NOT NULL,
    permission_code text NOT NULL,
    PRIMARY KEY (role_code, permission_code)
) ON COMMIT DROP;

-- ADMIN: todo lo declarado.
INSERT INTO tmp_role_permission_decl (role_code, permission_code)
SELECT 'ADMIN', d.code FROM tmp_permission_decl d;

-- RECRUITER: lo operativo. Sin VACANCY_DELETE, CATALOG_MANAGE, USER_READ, USER_MANAGE ni
-- PERMISSION_MANAGE: antes del motor de permisos eran AdminOnly (ver V016 para el porqué).
INSERT INTO tmp_role_permission_decl (role_code, permission_code) VALUES
    ('RECRUITER', 'CANDIDATE_READ'),
    ('RECRUITER', 'CANDIDATE_CREATE'),
    ('RECRUITER', 'CANDIDATE_UPDATE'),
    ('RECRUITER', 'CANDIDATE_DELETE'),
    ('RECRUITER', 'VACANCY_READ'),
    ('RECRUITER', 'VACANCY_CREATE'),
    ('RECRUITER', 'VACANCY_UPDATE'),
    ('RECRUITER', 'APPLICATION_READ'),
    ('RECRUITER', 'APPLICATION_STAGE_UPDATE'),
    ('RECRUITER', 'APPLICATION_ENROL'),
    ('RECRUITER', 'EVALUATION_READ'),
    ('RECRUITER', 'EVALUATION_SAVE'),
    ('RECRUITER', 'SNAPSHOT_READ'),
    ('RECRUITER', 'REPORT_READ'),
    ('RECRUITER', 'CATALOG_READ'),
    ('RECRUITER', 'CLIENT_MANAGE');

-- CANDIDATE: ninguno. Sus rutas son las del formulario propio (CandidateOnly) y
-- PermissionAuthorizationHandler nunca le concede un permiso de staff.

-- ---------------------------------------------------------------- guardas

DO $$
DECLARE
    v_bad text;
BEGIN
    SELECT string_agg(DISTINCT d.role_code, ', ') INTO v_bad
      FROM tmp_role_permission_decl d
     WHERE NOT EXISTS (SELECT 1 FROM role r WHERE r.code = d.role_code);
    IF v_bad IS NOT NULL THEN
        RAISE EXCEPTION 'R__permission_matrix: roles declarados que no existen: %', v_bad;
    END IF;

    SELECT string_agg(DISTINCT d.permission_code, ', ') INTO v_bad
      FROM tmp_role_permission_decl d
     WHERE NOT EXISTS (SELECT 1 FROM tmp_permission_decl p WHERE p.code = d.permission_code);
    IF v_bad IS NOT NULL THEN
        RAISE EXCEPTION 'R__permission_matrix: reparto con permisos fuera del catálogo: %', v_bad;
    END IF;
END;
$$;

-- ---------------------------------------------------------------- catálogo

INSERT INTO permission (code, name, description, category, sort_order, active)
SELECT d.code, d.name, d.description, d.category, d.sort_order, true
  FROM tmp_permission_decl d
ON CONFLICT (code) DO UPDATE
   SET name        = EXCLUDED.name,
       description = EXCLUDED.description,
       category    = EXCLUDED.category,
       sort_order  = EXCLUDED.sort_order,
       active      = true;

-- Retirado, no borrado: ver la cabecera. Cada cambio sale como NOTICE en el log del pipeline:
-- un permiso que se apaga es un acceso que alguien pierde, y eso no puede pasar en silencio.
DO $$
DECLARE
    v record;
BEGIN
    FOR v IN
        SELECT p.code FROM permission p
         WHERE p.active
           AND NOT EXISTS (SELECT 1 FROM tmp_permission_decl d WHERE d.code = p.code)
         ORDER BY p.code
    LOOP
        RAISE NOTICE 'R__permission_matrix: permiso retirado (active = false): %', v.code;
    END LOOP;
END;
$$;

UPDATE permission p
   SET active = false
 WHERE p.active
   AND NOT EXISTS (SELECT 1 FROM tmp_permission_decl d WHERE d.code = p.code);

-- ---------------------------------------------------------------- reparto por rol
-- Lo que se agrega y lo que se quita, fila por fila, como NOTICE antes de hacerlo. En un
-- despliegue normal no sale ninguno; si sale, alguien cambió el reparto (acá o a mano en la base).

DO $$
DECLARE
    v record;
BEGIN
    FOR v IN
        SELECT d.role_code, d.permission_code
          FROM tmp_role_permission_decl d
          JOIN role r       ON r.code = d.role_code
          JOIN permission p ON p.code = d.permission_code
         WHERE NOT EXISTS (SELECT 1 FROM role_permission rp
                            WHERE rp.role_id = r.id AND rp.permission_id = p.id)
         ORDER BY 1, 2
    LOOP
        RAISE NOTICE 'R__permission_matrix: role_permission agregado: % -> %', v.role_code, v.permission_code;
    END LOOP;

    FOR v IN
        SELECT r.code AS role_code, p.code AS permission_code
          FROM role_permission rp
          JOIN role r       ON r.id = rp.role_id
          JOIN permission p ON p.id = rp.permission_id
         WHERE NOT EXISTS (SELECT 1 FROM tmp_role_permission_decl d
                            WHERE d.role_code = r.code AND d.permission_code = p.code)
         ORDER BY 1, 2
    LOOP
        RAISE NOTICE 'R__permission_matrix: role_permission borrado: % -> %', v.role_code, v.permission_code;
    END LOOP;
END;
$$;

INSERT INTO role_permission (role_id, permission_id)
SELECT r.id, p.id
  FROM tmp_role_permission_decl d
  JOIN role r       ON r.code = d.role_code
  JOIN permission p ON p.code = d.permission_code
ON CONFLICT (role_id, permission_id) DO NOTHING;

DELETE FROM role_permission rp
 USING role r, permission p
 WHERE rp.role_id = r.id
   AND rp.permission_id = p.id
   AND NOT EXISTS (
       SELECT 1 FROM tmp_role_permission_decl d
        WHERE d.role_code = r.code AND d.permission_code = p.code
   );

COMMIT;

-- ROLLBACK;
