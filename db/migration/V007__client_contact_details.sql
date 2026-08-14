-- V007__client_contact_details.sql
-- Completes the client company record with contact person, phone numbers, email and tax ID (NIT).
-- All columns are nullable so existing clients and quick-creation from vacancies continue to work.
-- NIT is unique when provided (partial index) to prevent registering the same company twice.

BEGIN TRANSACTION;

ALTER TABLE client
    ADD COLUMN contact_name    varchar(200) NULL,
    ADD COLUMN contact_phone_1 varchar(20)  NULL,
    ADD COLUMN contact_phone_2 varchar(20)  NULL,
    ADD COLUMN email           varchar(254) NULL,
    ADD COLUMN nit             varchar(15)  NULL;

CREATE UNIQUE INDEX ux_client_nit ON client (nit) WHERE nit IS NOT NULL;

COMMIT;
-- ROLLBACK;
