-- V013__candidate_photo.sql
-- Relative path to the candidate's profile photo (persisted outside the database).

ALTER TABLE candidate
    ADD COLUMN photo_path varchar(500) NULL;

-- ROLLBACK;
-- ALTER TABLE candidate DROP COLUMN IF EXISTS photo_path;
