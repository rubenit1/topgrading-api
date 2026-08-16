-- V012__leaving_reason_relabel.sql
-- Re-labels the leaving reasons to the wording Assertive uses, and removes the English
-- terminology of the source methodology from the database.
--
-- Two changes, one reason each:
--
-- 1. LABELS. 'Desvinculación Forzada' becomes 'Despido', and 'Otras Circunstancias' becomes
--    'Reorganización'. The old 'C' covered both being fired and being cut in a restructuring;
--    those are different facts about a candidate and the recruiter needs to tell them apart.
--    Code 'D' had zero rows in production when this ran, so re-labelling it misrepresents
--    nothing. Codes are untouched: they are the primary key and they are referenced by `job`.
--    Ordering by code (A, B, C, D, N) yields the business order, so no sort column is needed.
--
--    Note the escape hatch is gone: there is no longer an "other" option. If a reason outside
--    these five turns up, the answer is a new row here, not forcing a wrong one.
--
-- 2. original_label IS DROPPED. It held the English terms of the source methodology
--    ('My Choice', 'Mutual Decision', "Employer's Choice", 'Not Leaving', 'Other
--    Circumstances') and travelled to the client in the `extra` column of fn_catalog_list.
--    Nothing in the frontend read it. It is removed for the same legal reason the product
--    stopped naming the methodology anywhere a user can see.
--
-- Error codes returned: none. Pure DDL/DML.

BEGIN;

UPDATE leaving_reason SET label = 'Renuncia'       WHERE code = 'A';
UPDATE leaving_reason SET label = 'Decisión mutua' WHERE code = 'B';
UPDATE leaving_reason SET label = 'Despido'        WHERE code = 'C';
UPDATE leaving_reason SET label = 'Reorganización' WHERE code = 'D';
UPDATE leaving_reason SET label = 'Aún laborando'  WHERE code = 'N';

ALTER TABLE leaving_reason DROP COLUMN original_label;

COMMIT;

-- ROLLBACK;
