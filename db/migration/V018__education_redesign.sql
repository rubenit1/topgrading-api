-- V018__education_redesign.sql
-- Redesign education section:
--   1. University catalog (17 Guatemalan universities + custom text support for "Otra")
--   2. Education status catalog (Cursando, En pausa, Pensum cerrado, Finalizada)
--   3. Level-to-status mapping (education_level_status)
--   4. Education table structure updates: university_id, education_status_id, term_regime, term_number

-- ============================================================
-- 1. University Catalogue
-- ============================================================
CREATE TABLE university (
    id      smallint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name    varchar(120) NOT NULL UNIQUE,
    active  boolean      NOT NULL DEFAULT true
);

INSERT INTO university (name) VALUES
    ('Universidad de San Carlos de Guatemala'),
    ('Universidad Rafael Landívar'),
    ('Universidad del Valle de Guatemala'),
    ('Universidad Mariano Gálvez'),
    ('Universidad Francisco Marroquín'),
    ('Universidad Galileo'),
    ('Universidad Rural'),
    ('Universidad Mesoamericana'),
    ('Universidad Panamericana'),
    ('Universidad de San Pablo'),
    ('Universidad del Istmo'),
    ('Universidad InterNaciones'),
    ('Universidad de Occidente'),
    ('Universidad Da Vinci de Guatemala'),
    ('Universidad Regional de Guatemala'),
    ('Universidad Juan José Arévalo Bermejo'),
    ('Universidad Americana');

-- ============================================================
-- 2. Education Status Catalogue & Level Mapping
-- ============================================================
CREATE TABLE education_status (
    id          smallint     GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name        varchar(40)  NOT NULL UNIQUE,
    needs_term  boolean      NOT NULL,
    sort_order  smallint     NOT NULL,
    active      boolean      NOT NULL DEFAULT true
);

INSERT INTO education_status (name, needs_term, sort_order) VALUES
    ('Cursando',        true,  1),
    ('En pausa',        true,  2),
    ('Pensum cerrado',  false, 3),
    ('Finalizada',      false, 4);

-- Postgraduate studies. Optional like the other university levels, and last in the ordering.
-- Seeded here rather than in V002 because it only becomes answerable once the status catalogue
-- below exists: a level with no valid statuses would block the form for anyone who filled it in.
INSERT INTO education_level (name, sort_order, required) VALUES ('Posgrado', 4, false);

CREATE TABLE education_level_status (
    education_level_id  smallint NOT NULL REFERENCES education_level(id),
    education_status_id smallint NOT NULL REFERENCES education_status(id),
    PRIMARY KEY (education_level_id, education_status_id)
);
CREATE INDEX ix_education_level_status_status_id ON education_level_status(education_status_id);

-- Mapping:
--   Diversificado: Cursando, En pausa, Finalizada (NO Pensum cerrado — school has no pensum)
--   Licenciatura:  Cursando, En pausa, Pensum cerrado, Finalizada
--   Maestría:      Cursando, En pausa, Pensum cerrado, Finalizada
--   Posgrado:      Cursando, En pausa, Pensum cerrado, Finalizada
INSERT INTO education_level_status (education_level_id, education_status_id)
SELECT el.id, es.id
  FROM education_level el
  CROSS JOIN education_status es
 WHERE (el.name = 'Diversificado' AND es.name IN ('Cursando', 'En pausa', 'Finalizada'))
    OR (el.name IN ('Licenciatura', 'Maestría', 'Posgrado')
        AND es.name IN ('Cursando', 'En pausa', 'Pensum cerrado', 'Finalizada'));

-- ============================================================
-- 3. Education table modifications
-- ============================================================
ALTER TABLE education DROP COLUMN IF EXISTS progress;

-- The status is constrained against the LEVEL-to-status mapping, not against the flat catalogue:
-- a composite FK is what stops Diversificado from carrying "Pensum cerrado", which the mapping
-- above excludes on purpose. It does not fire while education_status_id is NULL, which is the
-- draft state. fn_form_save_education enforces the same rule; this is the schema-level floor.
ALTER TABLE education ADD COLUMN education_status_id smallint NULL REFERENCES education_status(id);
CREATE INDEX ix_education_education_status_id ON education(education_status_id);

ALTER TABLE education ADD CONSTRAINT fk_education_level_status
    FOREIGN KEY (education_level_id, education_status_id)
    REFERENCES education_level_status(education_level_id, education_status_id);

ALTER TABLE education ADD COLUMN university_id smallint NULL REFERENCES university(id);
CREATE INDEX ix_education_university_id ON education(university_id);

ALTER TABLE education ALTER COLUMN institution DROP NOT NULL;

ALTER TABLE education ADD COLUMN term_regime char(1) NULL;
ALTER TABLE education ADD COLUMN term_number smallint NULL;

-- Checks:
-- (1) Where the studies took place. Diversificado is schools, which have no catalogue, so it
--     always carries free text. University levels carry EXACTLY ONE of the two: a catalogue
--     entry, or free text for "Otra". Both set is a contradiction; neither set is a record that
--     does not say where the person studied, which is the whole point of the field.
--     `education_level_id = 1` is Diversificado (first row of the V002 seed); a CHECK cannot
--     subquery the catalogue, so the id is pinned here on purpose. fn_form_save_education
--     enforces the same rule by level NAME — see the note in ARQUITECTURA §6.4.
ALTER TABLE education ADD CONSTRAINT chk_education_institution
    CHECK (
        (education_level_id = 1
             AND university_id IS NULL
             AND institution IS NOT NULL AND btrim(institution) <> '')
     OR (education_level_id <> 1
             AND (university_id IS NOT NULL) <> (institution IS NOT NULL AND btrim(institution) <> ''))
    );

-- (2) Term regime and number are either both NULL or both present
ALTER TABLE education ADD CONSTRAINT chk_education_term_nullability
    CHECK ((term_regime IS NULL) = (term_number IS NULL));

-- (3) Term bounds. Bounds are five years of study at each regime's cadence:
--     'S' semester    = 2 per year  => 1..10
--     'T' trimester   = 4 per year  => 1..20
ALTER TABLE education ADD CONSTRAINT chk_education_term_bounds
    CHECK (
        term_regime IS NULL
     OR (term_regime = 'S' AND term_number BETWEEN 1 AND 10)
     OR (term_regime = 'T' AND term_number BETWEEN 1 AND 20)
    );

-- ROLLBACK;
-- ALTER TABLE education DROP CONSTRAINT IF EXISTS chk_education_term_bounds;
-- ALTER TABLE education DROP CONSTRAINT IF EXISTS chk_education_term_nullability;
-- ALTER TABLE education DROP CONSTRAINT IF EXISTS chk_education_institution;
-- ALTER TABLE education DROP CONSTRAINT IF EXISTS fk_education_level_status;
-- ALTER TABLE education DROP COLUMN IF EXISTS term_number;
-- ALTER TABLE education DROP COLUMN IF EXISTS term_regime;
-- ALTER TABLE education DROP COLUMN IF EXISTS university_id;
-- ALTER TABLE education DROP COLUMN IF EXISTS education_status_id;
-- ALTER TABLE education ADD COLUMN progress varchar(120) NULL;
-- UPDATE education SET institution = '(desconocida)' WHERE institution IS NULL;
-- ALTER TABLE education ALTER COLUMN institution SET NOT NULL;
-- DROP TABLE IF EXISTS education_level_status;
-- DROP TABLE IF EXISTS education_status;
-- DROP TABLE IF EXISTS university;
-- DELETE FROM education_level WHERE name = 'Posgrado';
