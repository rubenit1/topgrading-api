-- V001__schema.sql
-- Topgrading — full schema. PostgreSQL.
-- Rules: singular table names, snake_case, 3NF, soft delete via `active`,
--        workflow state lives in application_status (never mixed with `active`).
-- Types: smallint identity for catalogs (2 bytes; FKs repeated in fact tables),
--        integer identity for transactional tables, timestamptz always,
--        varchar(n) only where the limit is a business rule (RFC 5321: email <= 254).

BEGIN TRANSACTION;

-- ============================================================
-- 1. Security
-- ============================================================

CREATE TABLE role (
    id      smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code    varchar(20) NOT NULL UNIQUE,               -- ADMIN / RECRUITER / CANDIDATE
    name    varchar(50) NOT NULL,
    active  boolean     NOT NULL DEFAULT true
);

CREATE TABLE app_user (
    id                    integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    full_name             varchar(200) NOT NULL,
    email                 varchar(254) NOT NULL UNIQUE,   -- RFC 5321 max
    password_hash         varchar(255) NOT NULL,          -- BCrypt = 60 today; headroom for Argon2id
    password_expires_at   timestamptz  NULL,              -- only for system-generated passwords (72h); NULL = no expiry
    role_id               smallint     NOT NULL REFERENCES role(id),
    must_change_password  boolean      NOT NULL DEFAULT true,
    failed_login_count    smallint     NOT NULL DEFAULT 0,
    locked_until          timestamptz  NULL,              -- account lockout survives restarts (rate limiter does not)
    last_login_at         timestamptz  NULL,
    active                boolean      NOT NULL DEFAULT true,
    created_at            timestamptz  NOT NULL DEFAULT now(),
    created_by            integer      NULL REFERENCES app_user(id),
    updated_at            timestamptz  NULL,
    updated_by            integer      NULL REFERENCES app_user(id)
);
CREATE INDEX ix_app_user_role_id ON app_user(role_id);

-- Rotation policy: presenting a revoked/replaced token => revoke the whole family,
-- write audit_event, force re-login.
CREATE TABLE refresh_token (
    id              integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    app_user_id     integer     NOT NULL REFERENCES app_user(id),
    family_id       integer     NOT NULL,              -- one login = one family; reuse detection revokes the family
    token_hash      varchar(64) NOT NULL UNIQUE,       -- SHA-256 hex
    expires_at      timestamptz NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    revoked_at      timestamptz NULL,
    revoked_reason  varchar(30) NULL,                  -- ROTATED / LOGOUT / REUSE_DETECTED / PASSWORD_CHANGED
    replaced_by_id  integer     NULL REFERENCES refresh_token(id)
);
CREATE INDEX ix_refresh_token_app_user_id ON refresh_token(app_user_id, revoked_at);
CREATE INDEX ix_refresh_token_family_id   ON refresh_token(family_id);

-- One row per delivery; resend count is derived (3NF), never stored.
CREATE TABLE credential_delivery (
    id           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    app_user_id  integer     NOT NULL REFERENCES app_user(id),
    sent_at      timestamptz NOT NULL DEFAULT now(),
    sent_by      integer     NULL REFERENCES app_user(id)   -- NULL = system
);
CREATE INDEX ix_credential_delivery_app_user_id ON credential_delivery(app_user_id);

-- Self-service password reset ("forgot password"). Single use, short lived, stored hashed.
-- Admin-initiated resets do NOT use this table: they generate a new password directly and
-- set must_change_password, so there is no reset link to intercept.
CREATE TABLE password_reset_token (
    id            integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    app_user_id   integer     NOT NULL REFERENCES app_user(id),
    token_hash    varchar(64) NOT NULL UNIQUE,       -- SHA-256 hex; the raw token only ever goes in the e-mail
    expires_at    timestamptz NOT NULL,
    used_at       timestamptz NULL,                  -- single use: non-null means spent
    requested_ip  varchar(45) NULL,
    created_at    timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_password_reset_token_app_user_id ON password_reset_token(app_user_id, used_at);

-- Access & security audit trail. Written by the API on: login ok/failed, refresh,
-- refresh reuse detected, password change, credential resend, full application read,
-- snapshot export, status change, DPI search. Read-only for Admin.
CREATE TABLE audit_event (
    id           bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    app_user_id  integer      NULL REFERENCES app_user(id),   -- NULL = anonymous (e.g. failed login)
    action       varchar(40)  NOT NULL,                       -- LOGIN_OK / LOGIN_FAILED / EXPORT_SNAPSHOT / ...
    entity_name  varchar(40)  NULL,
    entity_id    integer      NULL,
    ip_address   varchar(45)  NULL,                           -- IPv6 max
    user_agent   varchar(300) NULL,
    detail       jsonb        NULL,
    occurred_at  timestamptz  NOT NULL DEFAULT now()
);
CREATE INDEX ix_audit_event_app_user_id ON audit_event(app_user_id, occurred_at);
CREATE INDEX ix_audit_event_action      ON audit_event(action, occurred_at);

-- ============================================================
-- 2. Catalogs (smallint ids: small domains, FKs repeated everywhere)
-- ============================================================

CREATE TABLE competency_category (
    id          smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name        varchar(50) NOT NULL UNIQUE,
    sort_order  smallint    NOT NULL,
    active      boolean     NOT NULL DEFAULT true
);

CREATE TABLE trainability (
    id          smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code        varchar(20) NOT NULL UNIQUE,           -- EASY / FEASIBLE / HARD
    name        varchar(80) NOT NULL,
    sort_order  smallint    NOT NULL,
    active      boolean     NOT NULL DEFAULT true
);

CREATE TABLE competency (
    id               smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    number           smallint     NOT NULL UNIQUE,     -- original Topgrading number (1-50); Assertive's identifier
    name             varchar(120) NOT NULL,
    definition       text         NOT NULL,
    category_id      smallint     NOT NULL REFERENCES competency_category(id),
    trainability_id  smallint     NULL REFERENCES trainability(id),
    active           boolean      NOT NULL DEFAULT true,
    created_at       timestamptz  NOT NULL DEFAULT now(),
    created_by       integer      NULL REFERENCES app_user(id),
    updated_at       timestamptz  NULL,
    updated_by       integer      NULL REFERENCES app_user(id)
);
CREATE INDEX ix_competency_category_id     ON competency(category_id);
CREATE INDEX ix_competency_trainability_id ON competency(trainability_id);

CREATE TABLE competency_question (
    id             smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    competency_id  smallint    NOT NULL REFERENCES competency(id),
    question_text  text        NOT NULL,
    sort_order     smallint    NOT NULL,
    active         boolean     NOT NULL DEFAULT true,
    created_at     timestamptz NOT NULL DEFAULT now(),
    created_by     integer     NULL REFERENCES app_user(id),
    updated_at     timestamptz NULL,
    updated_by     integer     NULL REFERENCES app_user(id),
    UNIQUE (competency_id, sort_order)
);
CREATE INDEX ix_competency_question_competency_id ON competency_question(competency_id);

CREATE TABLE position_template (
    id      smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code    varchar(20) NOT NULL UNIQUE,               -- ADMINISTRATIVE / SUPERVISORY / EXECUTIVE
    name    varchar(80) NOT NULL,
    active  boolean     NOT NULL DEFAULT true
);

CREATE TABLE position_template_competency (
    position_template_id  smallint NOT NULL REFERENCES position_template(id),
    competency_id         smallint NOT NULL REFERENCES competency(id),
    PRIMARY KEY (position_template_id, competency_id)
);
CREATE INDEX ix_position_template_competency_competency_id
    ON position_template_competency(competency_id);

CREATE TABLE education_level (
    id          smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name        varchar(80) NOT NULL UNIQUE,
    sort_order  smallint    NOT NULL,
    required    boolean     NOT NULL DEFAULT false,    -- Diversificado is mandatory
    active      boolean     NOT NULL DEFAULT true
);

CREATE TABLE leaving_reason (
    code            char(1)     PRIMARY KEY,           -- A / B / C / N / D
    label           varchar(80) NOT NULL,              -- business text, Spanish
    original_label  varchar(80) NOT NULL,              -- Topgrading original, English
    active          boolean     NOT NULL DEFAULT true
);

CREATE TABLE supervisor_rating (
    code        char(1)     PRIMARY KEY,               -- 5 / 4 / 3 / 2 / 1 / I
    label       varchar(80) NOT NULL,
    color_hex   char(7)     NOT NULL,                  -- #RRGGBB
    sort_order  smallint    NOT NULL,
    active      boolean     NOT NULL DEFAULT true
);

CREATE TABLE application_status (
    id          smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code        varchar(20) NOT NULL UNIQUE,           -- INVITED ... REJECTED
    name        varchar(80) NOT NULL,                  -- business text, Spanish
    sort_order  smallint    NOT NULL,
    active      boolean     NOT NULL DEFAULT true
);

CREATE TABLE flag_type (
    id      smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code    varchar(30)  NOT NULL UNIQUE,              -- DATE_OVERLAP / EMPLOYMENT_GAP / MULTIPLE_CURRENT_JOBS
    name    varchar(120) NOT NULL,
    active  boolean      NOT NULL DEFAULT true
);

-- ============================================================
-- 3. Process
-- ============================================================

CREATE TABLE client (
    id          integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name        varchar(200) NOT NULL,
    active      boolean      NOT NULL DEFAULT true,
    created_at  timestamptz  NOT NULL DEFAULT now(),
    created_by  integer      NULL REFERENCES app_user(id),
    updated_at  timestamptz  NULL,
    updated_by  integer      NULL REFERENCES app_user(id)
);

CREATE TABLE vacancy (
    id                    integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    client_id             integer      NOT NULL REFERENCES client(id),
    position_name         varchar(200) NOT NULL,
    position_template_id  smallint     NOT NULL REFERENCES position_template(id),
    recruiter_id          integer      NOT NULL REFERENCES app_user(id),
    open                  boolean      NOT NULL DEFAULT true,   -- workflow: open/closed
    active                boolean      NOT NULL DEFAULT true,   -- soft delete
    created_at            timestamptz  NOT NULL DEFAULT now(),
    created_by            integer      NULL REFERENCES app_user(id),
    updated_at            timestamptz  NULL,
    updated_by            integer      NULL REFERENCES app_user(id)
);
CREATE INDEX ix_vacancy_client_id            ON vacancy(client_id);
CREATE INDEX ix_vacancy_position_template_id ON vacancy(position_template_id);
CREATE INDEX ix_vacancy_recruiter_id         ON vacancy(recruiter_id);

-- Competencies evaluated in this vacancy. Preloaded from the template, editable, no count limit.
CREATE TABLE vacancy_competency (
    vacancy_id     integer  NOT NULL REFERENCES vacancy(id),
    competency_id  smallint NOT NULL REFERENCES competency(id),
    PRIMARY KEY (vacancy_id, competency_id)
);
CREATE INDEX ix_vacancy_competency_competency_id ON vacancy_competency(competency_id);

CREATE TABLE vacancy_culture_question (
    id             integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    vacancy_id     integer  NOT NULL REFERENCES vacancy(id),
    question_text  text     NOT NULL,
    sort_order     smallint NOT NULL CHECK (sort_order BETWEEN 1 AND 3),   -- max 3 per vacancy
    active         boolean  NOT NULL DEFAULT true,
    UNIQUE (vacancy_id, sort_order),
    UNIQUE (vacancy_id, id)                            -- enables composite FK from application_culture_answer
);
CREATE INDEX ix_vacancy_culture_question_vacancy_id ON vacancy_culture_question(vacancy_id);

-- The person. Persists across processes. Name/email live in app_user (3NF).
CREATE TABLE candidate (
    id           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    app_user_id  integer     NOT NULL UNIQUE REFERENCES app_user(id),
    national_id  varchar(20) NOT NULL UNIQUE,          -- DPI (13 digits; margin for format variants)
    active       boolean     NOT NULL DEFAULT true,
    created_at   timestamptz NOT NULL DEFAULT now(),
    created_by   integer     NULL REFERENCES app_user(id),
    updated_at   timestamptz NULL,
    updated_by   integer     NULL REFERENCES app_user(id)
);

-- Participation of a candidate in one vacancy. Every form/evaluation row hangs from here.
CREATE TABLE application (
    id            integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    candidate_id  integer     NOT NULL REFERENCES candidate(id),
    vacancy_id    integer     NOT NULL REFERENCES vacancy(id),
    status_id     smallint    NOT NULL REFERENCES application_status(id),
    submitted_at  timestamptz NULL,                    -- set on form submit; freezes writing
    active        boolean     NOT NULL DEFAULT true,
    created_at    timestamptz NOT NULL DEFAULT now(),
    created_by    integer     NULL REFERENCES app_user(id),
    updated_at    timestamptz NULL,
    updated_by    integer     NULL REFERENCES app_user(id),
    consent_accepted_at timestamptz NULL,               -- TORC / personal-data consent (includes third-party supervisor data)
    UNIQUE (candidate_id, vacancy_id),
    UNIQUE (id, vacancy_id)                             -- enables composite FKs that pin children to THIS vacancy
);
CREATE INDEX ix_application_vacancy_id ON application(vacancy_id);
CREATE INDEX ix_application_status_id  ON application(status_id);

-- ============================================================
-- 4. Professional history (filled by the candidate)
-- ============================================================

-- A row for the required level (Diversificado) must exist at submit — enforced by service.
CREATE TABLE education (
    id                  integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    application_id      integer      NOT NULL REFERENCES application(id),
    education_level_id  smallint     NOT NULL REFERENCES education_level(id),
    institution         varchar(200) NOT NULL,
    program_name        varchar(200) NOT NULL,
    progress            varchar(120) NULL,             -- e.g. "pensum cerrado", "en curso"
    created_at          timestamptz  NOT NULL DEFAULT now(),
    created_by          integer      NULL REFERENCES app_user(id),
    updated_at          timestamptz  NULL,
    updated_by          integer      NULL REFERENCES app_user(id),
    UNIQUE (application_id, education_level_id)        -- one row per level; index also covers application_id lookups
);
CREATE INDEX ix_education_education_level_id ON education(education_level_id);

CREATE TABLE job (
    id                      integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    application_id          integer       NOT NULL REFERENCES application(id),
    sort_order              smallint      NOT NULL CHECK (sort_order BETWEEN 1 AND 5),
    company_name            varchar(200)  NOT NULL,
    position_name           varchar(200)  NOT NULL,
    start_date              date          NOT NULL,
    end_date                date          NULL,        -- NULL iff still employed (leaving_reason 'N'); no separate flag (3NF)
    monthly_salary          numeric(12,2) NOT NULL CHECK (monthly_salary > 0),
    leaving_reason_code     char(1)       NOT NULL REFERENCES leaving_reason(code),
    supervisor_rating_code  char(1)       NOT NULL REFERENCES supervisor_rating(code),
    -- TORC: supervisor identity is mandatory; at least one contact channel
    supervisor_name         varchar(200)  NOT NULL,
    supervisor_title        varchar(200)  NOT NULL,
    supervisor_phone        varchar(30)   NULL,
    supervisor_email        varchar(254)  NULL,
    created_at              timestamptz   NOT NULL DEFAULT now(),
    created_by              integer       NULL REFERENCES app_user(id),
    updated_at              timestamptz   NULL,
    updated_by              integer       NULL REFERENCES app_user(id),
    UNIQUE (application_id, sort_order),               -- index also covers application_id lookups
    CHECK (end_date IS NULL OR end_date >= start_date),
    CHECK ((leaving_reason_code = 'N') = (end_date IS NULL)),  -- still employed <=> no end date; single source of truth
    CHECK (supervisor_phone IS NOT NULL OR supervisor_email IS NOT NULL)
);
CREATE INDEX ix_job_leaving_reason_code    ON job(leaving_reason_code);
CREATE INDEX ix_job_supervisor_rating_code ON job(supervisor_rating_code);

-- ============================================================
-- 5. Evaluation (filled by the recruiter)
-- ============================================================

CREATE TABLE job_interview (
    id                     integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    job_id                 integer     NOT NULL UNIQUE REFERENCES job(id),
    successes              text        NULL,
    failures               text        NULL,
    supervisor_strengths   text        NULL,
    supervisor_weaknesses  text        NULL,
    overall_performance    text        NULL,
    real_leaving_reason    text        NULL,           -- may differ from what the candidate declared
    created_at             timestamptz NOT NULL DEFAULT now(),
    created_by             integer     NULL REFERENCES app_user(id),
    updated_at             timestamptz NULL,
    updated_by             integer     NULL REFERENCES app_user(id)
);

-- vacancy_id pins the score to the application's own vacancy AND to a competency
-- actually selected for that vacancy (two composite FKs). Cross-vacancy rows are impossible.
CREATE TABLE application_competency_score (
    application_id  integer     NOT NULL REFERENCES application(id),
    vacancy_id      integer     NOT NULL,
    competency_id   smallint    NOT NULL REFERENCES competency(id),
    score           smallint    NOT NULL CHECK (score BETWEEN 1 AND 5),
    created_at      timestamptz NOT NULL DEFAULT now(),
    created_by      integer     NULL REFERENCES app_user(id),
    updated_at      timestamptz NULL,
    updated_by      integer     NULL REFERENCES app_user(id),
    PRIMARY KEY (application_id, competency_id),
    FOREIGN KEY (application_id, vacancy_id) REFERENCES application(id, vacancy_id),
    FOREIGN KEY (vacancy_id, competency_id)  REFERENCES vacancy_competency(vacancy_id, competency_id)
);
CREATE INDEX ix_application_competency_score_competency_id
    ON application_competency_score(competency_id);

CREATE TABLE application_competency_answer (
    id                      integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    application_id          integer     NOT NULL REFERENCES application(id),
    competency_question_id  smallint    NOT NULL REFERENCES competency_question(id),
    answer_text             text        NOT NULL,
    created_at              timestamptz NOT NULL DEFAULT now(),
    created_by              integer     NULL REFERENCES app_user(id),
    updated_at              timestamptz NULL,
    updated_by              integer     NULL REFERENCES app_user(id),
    UNIQUE (application_id, competency_question_id)
);
CREATE INDEX ix_application_competency_answer_question_id
    ON application_competency_answer(competency_question_id);

-- Same cross-vacancy protection as application_competency_score.
CREATE TABLE application_culture_answer (
    id                           integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    application_id               integer     NOT NULL REFERENCES application(id),
    vacancy_id                   integer     NOT NULL,
    vacancy_culture_question_id  integer     NOT NULL REFERENCES vacancy_culture_question(id),
    answer_text                  text        NOT NULL,
    FOREIGN KEY (application_id, vacancy_id) REFERENCES application(id, vacancy_id),
    FOREIGN KEY (vacancy_id, vacancy_culture_question_id) REFERENCES vacancy_culture_question(vacancy_id, id),
    created_at                   timestamptz NOT NULL DEFAULT now(),
    created_by                   integer     NULL REFERENCES app_user(id),
    updated_at                   timestamptz NULL,
    updated_by                   integer     NULL REFERENCES app_user(id),
    UNIQUE (application_id, vacancy_culture_question_id)
);
CREATE INDEX ix_application_culture_answer_question_id
    ON application_culture_answer(vacancy_culture_question_id);

CREATE TABLE application_evaluation (
    application_id   integer     PRIMARY KEY REFERENCES application(id),
    exam_score       smallint    NULL CHECK (exam_score BETWEEN 0 AND 100),
    decision_reason  text        NULL,                 -- mandatory at close (enforced by service)
    decided_at       timestamptz NULL,
    decided_by       integer     NULL REFERENCES app_user(id),
    created_at       timestamptz NOT NULL DEFAULT now(),
    created_by       integer     NULL REFERENCES app_user(id),
    updated_at       timestamptz NULL,
    updated_by       integer     NULL REFERENCES app_user(id)
);

-- Automatic inconsistency flags, computed once at form submit and persisted.
CREATE TABLE application_flag (
    id              integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    application_id  integer     NOT NULL REFERENCES application(id),
    flag_type_id    smallint    NOT NULL REFERENCES flag_type(id),
    detail          text        NULL,                  -- e.g. which jobs overlap, gap range
    created_at      timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_application_flag_application_id ON application_flag(application_id);
CREATE INDEX ix_application_flag_flag_type_id   ON application_flag(flag_type_id);

COMMIT;
-- ROLLBACK;
