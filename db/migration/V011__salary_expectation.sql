-- V011__salary_expectation.sql
-- Candidate's salary expectation (per application/process).

ALTER TABLE application
    ADD COLUMN salary_expectation numeric(12,2) NULL
    CHECK (salary_expectation IS NULL OR salary_expectation >= 0);

-- ROLLBACK;
-- ALTER TABLE application DROP COLUMN IF EXISTS salary_expectation;
