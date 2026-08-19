-- V021__flag_detail_spanish.sql
-- The inconsistency flags carry a prose detail that the Snapshot renders verbatim to the
-- recruiter, and it shipped in English with an arrow: "2023-05 → 2023-11 (6 months)". The
-- generator (EmploymentFlagCalculator) now writes Spanish, but the text is stamped into
-- application_flag.detail at submit time, so every history already sent keeps the English wording
-- until it is rewritten here. Nothing regenerates it: a submitted form is frozen on purpose.
--
-- The three formats are deterministic, which is what makes rewriting them safe:
--   EMPLOYMENT_GAP        'YYYY-MM → YYYY-MM (N months)'  /  '(1 month)'
--   DATE_OVERLAP          'Jobs A and B'
--   MULTIPLE_CURRENT_JOBS 'Jobs A, B, C'
-- Anything that does not match is left untouched rather than mangled.

-- Gaps of exactly one month: singular, so it does not read "1 meses".
UPDATE application_flag
   SET detail = regexp_replace(
           detail,
           '^(\d{4}-\d{2}) → (\d{4}-\d{2}) \(1 months?\)$',
           'de \1 a \2 (1 mes)')
 WHERE detail ~ '^\d{4}-\d{2} → \d{4}-\d{2} \(1 months?\)$';

UPDATE application_flag
   SET detail = regexp_replace(
           detail,
           '^(\d{4}-\d{2}) → (\d{4}-\d{2}) \((\d+) months?\)$',
           'de \1 a \2 (\3 meses)')
 WHERE detail ~ '^\d{4}-\d{2} → \d{4}-\d{2} \(\d+ months?\)$';

UPDATE application_flag
   SET detail = regexp_replace(detail, '^Jobs (\d+) and (\d+)$', 'Empleos \1 y \2')
 WHERE detail ~ '^Jobs \d+ and \d+$';

-- Has to run after the "and" form above, or this one would swallow it.
UPDATE application_flag
   SET detail = regexp_replace(detail, '^Jobs (.+)$', 'Empleos \1')
 WHERE detail ~ '^Jobs .+$';

-- ROLLBACK;
-- Sin vuelta atrás automática: el texto en inglés no se puede reconstruir sin ambigüedad desde el
-- español, y es una etiqueta descriptiva, no un dato de negocio. Si hiciera falta, se regenera
-- desde job con EmploymentFlagCalculator.
