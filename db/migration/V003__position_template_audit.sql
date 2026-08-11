-- V003__position_template_audit.sql
-- Templates govern which competencies every future vacancy preloads, so changing one is a
-- configuration decision that must carry a name and a timestamp like every other table.

BEGIN TRANSACTION;

ALTER TABLE position_template
    ADD COLUMN created_at timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN created_by integer     NULL REFERENCES app_user(id),
    ADD COLUMN updated_at timestamptz NULL,
    ADD COLUMN updated_by integer     NULL REFERENCES app_user(id);

COMMIT;
-- ROLLBACK;
