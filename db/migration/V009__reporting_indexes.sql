-- V009: Reporting indexes for range filters, monthly grouping and conversion speed
-- Supporting the reporting view (vw_reporting_application) and reporting functions.

-- 1. Index on application created_at for global date range filtering and monthly grouping
CREATE INDEX IF NOT EXISTS ix_application_created_at
    ON application (created_at);

-- 2. Composite index on application (vacancy_id, created_at) for client-specific and vacancy-specific date range queries
CREATE INDEX IF NOT EXISTS ix_application_vacancy_created_at
    ON application (vacancy_id, created_at);

-- 3. Partial index on application submitted_at for submission time analysis
CREATE INDEX IF NOT EXISTS ix_application_submitted_at
    ON application (submitted_at)
    WHERE submitted_at IS NOT NULL;

-- 4. Index on vacancy created_at for monthly vacancy opening counts
CREATE INDEX IF NOT EXISTS ix_vacancy_created_at
    ON vacancy (created_at);
