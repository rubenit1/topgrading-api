-- V019__vacancy_salary.sql
-- Salary range offered on a vacancy, and the final salary agreed when it closes. Neither is ever
-- shown to a candidate or to the hiring company: it stays behind VACANCY_READ, which only Admin
-- and Recruiter hold. fn_form_my_applications and fn_snapshot select explicit columns and never
-- touch these, so the exclusion is structural, not a filter that could be forgotten later.

-- ============================================================
-- 1. Close-reason catalogue
-- ============================================================
-- requires_salary drives whether closing demands a final amount: a hire needs one, a desisted or
-- cancelled process does not — forcing a number there would mean inventing a 0 that then
-- corrupts any average taken over closed vacancies.
CREATE TABLE vacancy_close_reason (
    id              smallint     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name            varchar(40)  NOT NULL UNIQUE,
    requires_salary boolean      NOT NULL,
    sort_order      smallint     NOT NULL,
    active          boolean      NOT NULL DEFAULT true
);

INSERT INTO vacancy_close_reason (name, requires_salary, sort_order) VALUES
    ('Contratado', true,  1),
    ('Desierto',   false, 2),
    ('Cancelado',  false, 3);

-- ============================================================
-- 2. Vacancy columns
-- ============================================================
-- Nullable first: the table already has rows (local dev; production is empty at the time of
-- this migration). Backfilled below, then locked to NOT NULL — a vacancy created after this
-- point always states its range up front, same as client_id or position_name.
ALTER TABLE vacancy ADD COLUMN salary_min numeric(12,2) NULL;
ALTER TABLE vacancy ADD COLUMN salary_max numeric(12,2) NULL;

UPDATE vacancy SET salary_min = 0, salary_max = 0 WHERE salary_min IS NULL;

ALTER TABLE vacancy ALTER COLUMN salary_min SET NOT NULL;
ALTER TABLE vacancy ALTER COLUMN salary_max SET NOT NULL;

ALTER TABLE vacancy ADD CONSTRAINT chk_vacancy_salary_range
    CHECK (salary_min >= 0 AND salary_max >= salary_min);

ALTER TABLE vacancy
    ADD COLUMN close_reason_id smallint     NULL REFERENCES vacancy_close_reason(id),
    ADD COLUMN final_salary    numeric(12,2) NULL;

CREATE INDEX ix_vacancy_close_reason_id ON vacancy(close_reason_id);

ALTER TABLE vacancy ADD CONSTRAINT chk_vacancy_final_salary
    CHECK (final_salary IS NULL OR final_salary >= 0);

-- A final salary needs a reason to explain it; a reason does not need a salary (Desierto and
-- Cancelado close with none). So the only state this rejects is an amount with no close reason.
-- Whether "Contratado" actually REQUIRES the salary is decided in fn_crud_vacancy against
-- requires_salary, not here — a CHECK cannot subquery the catalogue.
ALTER TABLE vacancy ADD CONSTRAINT chk_vacancy_close_reason_salary
    CHECK (NOT (close_reason_id IS NULL AND final_salary IS NOT NULL));

-- ROLLBACK;
-- ALTER TABLE vacancy DROP CONSTRAINT IF EXISTS chk_vacancy_close_reason_salary;
-- ALTER TABLE vacancy DROP CONSTRAINT IF EXISTS chk_vacancy_final_salary;
-- ALTER TABLE vacancy DROP COLUMN IF EXISTS final_salary;
-- ALTER TABLE vacancy DROP COLUMN IF EXISTS close_reason_id;
-- ALTER TABLE vacancy DROP CONSTRAINT IF EXISTS chk_vacancy_salary_range;
-- ALTER TABLE vacancy DROP COLUMN IF EXISTS salary_max;
-- ALTER TABLE vacancy DROP COLUMN IF EXISTS salary_min;
-- DROP TABLE IF EXISTS vacancy_close_reason;
