-- V015__permissions.sql
-- Granular permissions schema and baseline seed.
--
-- Three-tier model:
--   1. permission: Master catalog of securable actions.
--   2. role_permission: Baseline capabilities per role (ADMIN, RECRUITER, CANDIDATE).
--   3. user_permission: Explicit per-user overrides where granted=false (negation) always wins.

-- 1. Master permission catalog
CREATE TABLE permission (
    id          smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code        varchar(60)  NOT NULL UNIQUE,
    name        varchar(100) NOT NULL,
    description text,
    category    varchar(50)  NOT NULL,
    sort_order  smallint     NOT NULL DEFAULT 0,
    active      boolean      NOT NULL DEFAULT true,
    created_at  timestamptz  NOT NULL DEFAULT now()
);

CREATE INDEX idx_permission_category ON permission(category, sort_order);

-- 2. Role baseline permissions
CREATE TABLE role_permission (
    role_id       smallint NOT NULL REFERENCES role(id) ON DELETE CASCADE,
    permission_id smallint NOT NULL REFERENCES permission(id) ON DELETE CASCADE,
    created_at    timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (role_id, permission_id)
);

-- 3. Per-user permission overrides (granted: true = explicit grant, false = explicit negation/revocation)
CREATE TABLE user_permission (
    app_user_id   integer     NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
    permission_id smallint    NOT NULL REFERENCES permission(id) ON DELETE CASCADE,
    granted       boolean     NOT NULL,
    assigned_by   integer     NOT NULL REFERENCES app_user(id),
    assigned_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (app_user_id, permission_id)
);

CREATE INDEX idx_user_permission_user ON user_permission(app_user_id);

-- ============================================================
-- Seed catalog of permissions
-- ============================================================
INSERT INTO permission (code, name, description, category, sort_order) VALUES
    -- Candidates
    ('CANDIDATE_READ',            'Ver candidatos',                    'Permite buscar y ver fichas de candidatos, fotos y datos de contacto.',   'Candidatos',                1),
    ('CANDIDATE_CREATE',          'Inscribir y dar de alta candidatos', 'Permite crear candidatos y enrolarlos en vacantes o en el banco.',      'Candidatos',                2),
    ('CANDIDATE_UPDATE',          'Editar datos de contacto',          'Permite actualizar nombre y correo de candidatos.',                       'Candidatos',                3),
    ('CANDIDATE_DELETE',          'Desactivar candidatos',             'Permite dar de baja candidatos en el sistema.',                           'Candidatos',                4),

    -- Vacancies & Applications
    ('VACANCY_READ',              'Ver vacantes y postulaciones',      'Permite consultar vacantes, postulaciones y preguntas de cultura.',       'Vacantes y Postulaciones',  1),
    ('VACANCY_CREATE',            'Crear vacantes',                    'Permite abrir nuevos procesos de selección.',                             'Vacantes y Postulaciones',  2),
    ('VACANCY_UPDATE',            'Editar vacantes',                   'Permite modificar vacantes, competencias y preguntas de cultura.',        'Vacantes y Postulaciones',  3),
    ('VACANCY_DELETE',            'Desactivar vacantes',               'Permite dar de baja procesos creados por error.',                         'Vacantes y Postulaciones',  4),
    ('APPLICATION_READ',          'Ver detalle de postulaciones',      'Permite consultar el estado y avance de las postulaciones.',              'Vacantes y Postulaciones',  5),
    ('APPLICATION_STAGE_UPDATE',  'Avanzar etapas de postulación',     'Permite descartar candidatos o cambiar la etapa del proceso.',            'Vacantes y Postulaciones',  6),
    ('APPLICATION_ENROL',         'Inscribir candidatos en vacante',   'Permite asociar un candidato existente o nuevo a una vacante.',          'Vacantes y Postulaciones',  7),

    -- Evaluations & Reports
    ('EVALUATION_READ',           'Ver evaluaciones Topgrading',       'Permite ver calificaciones y notas de entrevistas.',                      'Evaluaciones e Informes',   1),
    ('EVALUATION_SAVE',           'Calificar evaluaciones',            'Permite registrar notas, banderas y calificaciones de competencias.',      'Evaluaciones e Informes',   2),
    ('SNAPSHOT_READ',             'Ver y exportar 360 Talent Profile', 'Permite visualizar y generar informes Snapshot y comparativos.',         'Evaluaciones e Informes',   3),
    ('REPORT_READ',               'Ver reportes gerenciales',          'Permite consultar reportes mensuales de clientes y reclutadoras.',         'Evaluaciones e Informes',   4),

    -- Catalogues
    ('CATALOG_READ',              'Ver catálogos',                     'Permite consultar clientes, plantillas de puestos y competencias.',       'Catálogos',                 1),
    ('CLIENT_MANAGE',             'Crear y editar empresas',           'Permite dar de alta clientes y editar su información de contacto.',       'Catálogos',                 2),
    ('CATALOG_MANAGE',            'Administrar competencias y puestos', 'Permite crear/editar competencias, preguntas y plantillas de puestos.',   'Catálogos',                 3),

    -- Users & Security
    ('USER_READ',                 'Ver usuarios',                      'Permite consultar la lista de usuarios del sistema.',                     'Usuarios y Seguridad',      1),
    ('USER_MANAGE',               'Administrar usuarios',              'Permite crear usuarios, editar datos y reenviar credenciales.',           'Usuarios y Seguridad',      2),
    ('PERMISSION_MANAGE',         'Administrar permisos',              'Permite asignar y revocar permisos granulares a usuarios.',               'Usuarios y Seguridad',      3);

-- ============================================================
-- Seed role defaults (Equivalence Baseline)
-- ============================================================

-- ADMIN: All permissions
INSERT INTO role_permission (role_id, permission_id)
SELECT r.id, p.id
  FROM role r
 CROSS JOIN permission p
 WHERE r.code = 'ADMIN';

-- RECRUITER: Operational permissions (all except User/Permission management, Catalog administration and Vacancy deletion)
INSERT INTO role_permission (role_id, permission_id)
SELECT r.id, p.id
  FROM role r
 CROSS JOIN permission p
 WHERE r.code = 'RECRUITER'
   AND p.code NOT IN ('USER_READ', 'USER_MANAGE', 'PERMISSION_MANAGE', 'CATALOG_MANAGE', 'VACANCY_DELETE');
