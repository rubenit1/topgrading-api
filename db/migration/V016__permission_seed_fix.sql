-- V016__permission_seed_fix.sql
-- Corrige el reparto de permisos de V015, que no reproducía lo que cada rol podía antes del
-- cambio de motor. Lo destapó la prueba de equivalencia
-- (`The_seed_gives_each_role_exactly_the_permissions_it_had_before`), que V015 no traía.
--
-- Cuatro desviaciones, todas verificadas contra el código anterior a `ac3c641`:
--
-- 1. CLIENT_MANAGE NO EXISTÍA EN LA TABLA. Se sembraron 20 permisos y la constante
--    `Perm.ClientManage = "CLIENT_MANAGE"` protege `POST /api/client` y `PUT /api/client/{id}`.
--    Una política que nombra un permiso inexistente no la satisface nadie: crear y editar
--    empresas quedó bloqueado en producción para todo el mundo, administrador incluido.
--    Antes eran `Staff`, así que va a ADMIN y a RECRUITER.
--
-- 2. RECRUITER ganó VACANCY_DELETE. Antes era `AdminOnly`, con la razón escrita en el propio
--    controlador: cerrar una vacante es el final reversible de un proceso, desactivarla no.
--
-- 3. RECRUITER ganó CATALOG_MANAGE. Antes era `AdminOnly`, y `CLAUDE.md` lo fija sin matices:
--    "CRUD de catálogos = AdminOnly".
--
-- 4. RECRUITER ganó USER_READ. Antes `GET /api/user` y `GET /api/user/{id}` eran `AdminOnly`.
--    `GET /api/user/recruiters` era `Staff` y sigue accesible: es otro endpoint.
--
-- Las tres últimas son ampliaciones de privilegio silenciosas. Ninguna prueba las veía porque
-- todas comprueban que alguien PUEDE hacer algo; nadie prueba lo que no debería poder.
--
-- Error codes returned: none. Pure DML.

BEGIN;

INSERT INTO permission (code, name, description, category)
VALUES ('CLIENT_MANAGE', 'Administrar empresas',
        'Crear y editar las empresas contratantes.', 'Catálogos')
ON CONFLICT (code) DO NOTHING;

INSERT INTO role_permission (role_id, permission_id)
SELECT r.id, p.id
  FROM role r CROSS JOIN permission p
 WHERE r.code IN ('ADMIN', 'RECRUITER') AND p.code = 'CLIENT_MANAGE'
ON CONFLICT DO NOTHING;

DELETE FROM role_permission rp
 USING role r, permission p
 WHERE rp.role_id = r.id AND rp.permission_id = p.id
   AND r.code = 'RECRUITER'
   AND p.code IN ('VACANCY_DELETE', 'CATALOG_MANAGE', 'USER_READ');

COMMIT;

-- ROLLBACK;
