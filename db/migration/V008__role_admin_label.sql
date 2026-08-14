-- V008__role_admin_label.sql
-- The ADMIN role is displayed as "Admin", not "Administrador".
--
-- The name is the label the recruiter reads on screen, so it is business text and lives in the
-- catalogue. The seed in V002 cannot be edited — an applied migration is never touched — so the
-- correction travels as its own version.
--
-- The code (`ADMIN`) is what every guard and policy compares against and does not change.

BEGIN TRANSACTION;

UPDATE role SET name = 'Admin' WHERE code = 'ADMIN';

COMMIT;
-- ROLLBACK;
