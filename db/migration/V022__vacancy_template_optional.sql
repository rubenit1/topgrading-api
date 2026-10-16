-- V022__vacancy_template_optional.sql
-- Una vacante ya no nace de una plantilla: la reclutadora elige sus competencias al crearla.
-- Lo pidió el negocio (oct-2026) al encontrarse con perfiles vacíos que bloqueaban la creación
-- sin que la pantalla dijera por qué.
--
-- La plantilla queda como referencia opcional y no se borra: las vacantes ya creadas la
-- conservan, la API todavía acepta crear desde una y el catálogo sigue vivo por si el negocio
-- vuelve a usarlas como punto de partida. La FK se mantiene; sólo deja de ser obligatoria.
--
-- No reescribe filas, sólo quita la restricción NOT NULL: no hay índice que reconstruir
-- (ix_vacancy_position_template_id sigue valiendo tal cual, con NULLs incluidos).
ALTER TABLE vacancy ALTER COLUMN position_template_id DROP NOT NULL;

-- ROLLBACK;
-- Sólo si ninguna vacante se creó sin plantilla; si las hay, este SET NOT NULL falla.
-- ALTER TABLE vacancy ALTER COLUMN position_template_id SET NOT NULL;
