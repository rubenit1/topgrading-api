-- V020__application_status_history.sql
-- History of application status transitions, and the timestamp a vacancy actually closed.
-- Neither exists today: status_id is overwritten in place (V001 application table) and closing
-- a vacancy only flips open=false while stamping updated_at, which a later edit also moves. Both
-- gaps mean the time spent in each phase of a process can never be reconstructed after the fact.

-- ============================================================
-- 1. application_status_history
-- ============================================================
-- NOTE: nothing writes to this table yet. The five places that move an application's status
-- (enrolment -> INVITED, fn_crud_candidate option S, form submit -> COMPLETED, and
-- fn_evaluation_decide -> ACCEPTED/REJECTED) still only overwrite application.status_id; wiring
-- them to also append here is the next step. The table is created first so that no further
-- history is lost while that lands.
--
-- Append-only log, same shape as audit_event: no active/updated_at, rows are never edited or
-- deleted. left_at is deliberately not a column — it is the next row's entered_at for the same
-- application_id (LEAD() over entered_at), and storing it would duplicate data that a second
-- write path could leave out of sync (the 3NF rule already applied to counts elsewhere in the
-- schema). The open phase's "left_at" is simply NULL/now() until the next transition lands.
CREATE TABLE application_status_history (
    id              integer     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    application_id  integer     NOT NULL REFERENCES application(id),
    status_id       smallint    NOT NULL REFERENCES application_status(id),
    entered_at      timestamptz NOT NULL DEFAULT now(),
    created_by      integer     NULL REFERENCES app_user(id)
);
CREATE INDEX ix_application_status_history_application_id ON application_status_history(application_id, entered_at);
CREATE INDEX ix_application_status_history_status_id      ON application_status_history(status_id);

-- Backfill: one row per existing application at its current status, entered_at = the best
-- timestamp on hand. Not a real history (the earlier phases were never recorded), but it means
-- every application has at least its current phase covered going forward instead of a gap.
INSERT INTO application_status_history (application_id, status_id, entered_at, created_by)
SELECT a.id, a.status_id, COALESCE(a.updated_at, a.created_at), a.updated_by
  FROM application a;

-- ============================================================
-- 2. vacancy.closed_at
-- ============================================================
-- updated_at is unusable for "how long was this vacancy open": any edit after closing moves it
-- too. NOTE: nothing populates this yet — this migration only adds the column. The intent is for
-- fn_crud_vacancy option O to set it when p_open = false and clear it on reopen, the same way it
-- already handles close_reason_id/final_salary (V019). Until that lands, the column stays NULL
-- for anything closed after this migration.
ALTER TABLE vacancy ADD COLUMN closed_at timestamptz NULL;

-- Backfill: vacancies already closed get updated_at as a best-effort closed_at, same reasoning
-- as the status_history backfill above.
UPDATE vacancy SET closed_at = updated_at WHERE open = false AND updated_at IS NOT NULL;

-- ROLLBACK;
-- ALTER TABLE vacancy DROP COLUMN IF EXISTS closed_at;
-- DROP TABLE IF EXISTS application_status_history;
