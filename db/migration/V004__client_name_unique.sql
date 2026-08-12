-- V004__client_name_unique.sql
-- The application already refused duplicate client names, but a check-then-insert loses the
-- race: two simultaneous POSTs both pass the EXISTS and both insert. Only the database can
-- make the rule hold. Partial so that a deactivated client never blocks reusing its name.

BEGIN TRANSACTION;

CREATE UNIQUE INDEX ux_client_name_active ON client (lower(name)) WHERE active;

COMMIT;
-- ROLLBACK;
