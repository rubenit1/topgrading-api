-- V010__reference_check.sql
-- Reference checks (TORC): supervisor rating and employment verification recorded during recruiter calls.

CREATE TABLE reference_outcome (
    code        char(1)      PRIMARY KEY,
    label       varchar(80)  NOT NULL,
    description text         NULL,
    sort_order  smallint     NOT NULL,
    active      boolean      NOT NULL DEFAULT true
);

INSERT INTO reference_outcome (code, label, description, sort_order) VALUES
('P', 'Pendiente', 'Todavía no se ha llamado', 1),
('C', 'Contactado', 'Se habló con la persona', 2),
('N', 'No contactado', 'No se logró contactar', 3),
('R', 'Rechazó', 'Se negó a dar referencia', 4);

CREATE TABLE reference_check (
    id                    integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    job_id                integer      NOT NULL UNIQUE REFERENCES job(id),
    outcome_code          char(1)      NOT NULL REFERENCES reference_outcome(code),
    contacted_at          timestamptz  NULL,
    verified_rating_code  char(1)      NULL REFERENCES supervisor_rating(code),
    verified_position     varchar(200) NULL,
    verified_dates_match  boolean      NULL,
    notes                 text         NULL,
    created_at            timestamptz  NOT NULL DEFAULT now(),
    created_by            integer      NULL REFERENCES app_user(id),
    updated_at            timestamptz  NULL,
    updated_by            integer      NULL REFERENCES app_user(id),
    CONSTRAINT ck_reference_check_verified_rating
        CHECK (verified_rating_code IS NULL OR outcome_code = 'C')
);

CREATE INDEX ix_reference_check_outcome_code ON reference_check(outcome_code);
CREATE INDEX ix_reference_check_verified_rating_code ON reference_check(verified_rating_code);

-- ROLLBACK;
-- DROP TABLE reference_check;
-- DROP TABLE reference_outcome;
