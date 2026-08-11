-- V002__seed.sql
-- Topgrading — seed data.
-- Sources: `50 competencias.xlsx` (Hoja2: the 50 competencies + Executive profile,
--          Hoja1: trainability), transcribed in catalogo_competencias.md.
-- Business-visible values in Spanish; codes in English.
-- NOTE: no app_user rows here — the initial Admin is created at deploy time
--       with credentials from User Secrets (never in the repo).
-- Pending from the owner (seeded as-is, revisit later):
--   * competency_question rows (the 50 bring no questions yet)
--   * ADMINISTRATIVE / SUPERVISORY template competencies (only EXECUTIVE documented)
--   * #38 trainability is an assumption (FEASIBLE) — flagged for confirmation
--   * #12 and #36 have no trainability in the source (NULL)

BEGIN TRANSACTION;

-- ============================================================
-- Roles
-- ============================================================
INSERT INTO role (code, name) VALUES
    ('ADMIN',     'Administrador'),
    ('RECRUITER', 'Reclutadora'),
    ('CANDIDATE', 'Candidato');

-- ============================================================
-- Application workflow states
-- ============================================================
INSERT INTO application_status (code, name, sort_order) VALUES
    ('INVITED',      'Invitado',             1),
    ('FILLING',      'En llenado',           2),
    ('COMPLETED',    'Completado',           3),
    ('INTERVIEWING', 'En entrevista',        4),
    ('EVALUATED',    'Evaluado',             5),
    ('PRESENTED',    'Presentado a cliente', 6),
    ('ACCEPTED',     'Aceptado',             7),
    ('REJECTED',     'Rechazado',            8);

-- ============================================================
-- Leaving reasons (Topgrading A/B/C/N/D)
-- ============================================================
INSERT INTO leaving_reason (code, label, original_label) VALUES
    ('A', 'Renuncia',               'My Choice'),
    ('B', 'Decisión Mutua',         'Mutual Decision'),
    ('C', 'Desvinculación Forzada', 'Employer''s Choice'),
    ('N', 'Aún Laborando',          'Not Leaving'),
    ('D', 'Otras Circunstancias',   'Other Circumstances');

-- ============================================================
-- Supervisor rating scale (colors from the review document palette)
-- ============================================================
INSERT INTO supervisor_rating (code, label, color_hex, sort_order) VALUES
    ('5', 'Excelente',           '#2E7D32', 1),
    ('4', 'Muy Bueno',           '#66A82C', 2),
    ('3', 'Bueno',               '#C9A400', 3),
    ('2', 'Regular',             '#E0701A', 4),
    ('1', 'Necesitaba Mejorar',  '#C62828', 5),
    ('I', 'Sin Información',     '#9AA0A6', 6);

-- ============================================================
-- Education levels
-- ============================================================
INSERT INTO education_level (name, sort_order, required) VALUES
    ('Diversificado', 1, true),
    ('Licenciatura',  2, false),
    ('Maestría',      3, false);

-- ============================================================
-- Flag types
-- ============================================================
INSERT INTO flag_type (code, name) VALUES
    ('DATE_OVERLAP',          'Traslape de fechas entre empleos'),
    ('EMPLOYMENT_GAP',        'Vacío laboral mayor a un mes'),
    ('MULTIPLE_CURRENT_JOBS', 'Más de un empleo marcado como actual');

-- ============================================================
-- Competency categories (the 6 Topgrading groups)
-- ============================================================
INSERT INTO competency_category (name, sort_order) VALUES
    ('Intelectual',   1),
    ('Personal',      2),
    ('Interpersonal', 3),
    ('Gestión',       4),
    ('Liderazgo',     5),
    ('Motivacional',  6);

-- ============================================================
-- Trainability (Hoja1)
-- ============================================================
INSERT INTO trainability (code, name, sort_order) VALUES
    ('EASY',     'Relativamente fácil de cambiar', 1),
    ('FEASIBLE', 'Difícil pero factible',          2),
    ('HARD',     'Muy difícil de cambiar',         3);

-- ============================================================
-- The 50 Topgrading competencies (Hoja2, definitions verbatim)
-- ============================================================
INSERT INTO competency (number, name, definition, category_id, trainability_id)
SELECT v.number, v.name, v.definition,
       (SELECT c.id FROM competency_category c WHERE c.name = v.category),
       (SELECT t.id FROM trainability t WHERE t.code = v.train)
FROM (VALUES
    -- Intelectual (1-12)
    (1,  'Inteligencia', 'Capacidad para adquirir, comprender y absorber información rápidamente, así como para estudiar rápido.', 'Intelectual', 'HARD'),
    (2,  'Habilidad de Análisis', 'Identifica problemas y oportunidades significantes. Analiza en profundidad los problemas y las personas. Distingue el trigo de la paja determinando las causas.', 'Intelectual', 'HARD'),
    (3,  'Juicio / Toma de Decisión', 'Lógica coherente, racionalidad y objetividad en la toma de decisiones. Ni indecisos ni decisiones precipitadas.', 'Intelectual', 'FEASIBLE'),
    (4,  'Habilidad Conceptual', 'Trata eficazmente no sólo cuestiones concretas y tangibles, sino además, asuntos abstractos y conceptuales.', 'Intelectual', 'HARD'),
    (5,  'Creatividad', 'Genera nuevos enfoques a los problemas o innovaciones a las mejores prácticas establecidas. Muestra imaginación.', 'Intelectual', 'HARD'),
    (6,  'Habilidad Estratégica', 'Determina las oportunidades y amenazas mediante un análisis exhaustivo de las tendencias actuales y futuras. Comprende el panorama general.', 'Intelectual', 'FEASIBLE'),
    (7,  'Pragmatismo', 'Genera un sentido común, realista con soluciones prácticas a los problemas.', 'Intelectual', 'FEASIBLE'),
    (8,  'Toma de Riesgos', 'Asume riesgos calculados, con resultados generalmente favorables. No pierde la confianza en el resultado.', 'Intelectual', 'EASY'),
    (9,  'Punta de Lanza', 'Constantemente se compara con las mejores prácticas y espera que los demás hagan lo mismo.', 'Intelectual', 'EASY'),
    (10, 'Educación', 'Cumple con los requisitos formales e informales requisitos educativos. Muestra un aprendizaje continuo.', 'Intelectual', 'EASY'),
    (11, 'Experiencia', 'Trabajo específico en su campo.', 'Intelectual', 'EASY'),
    (12, 'Trayectoria', 'Historial de éxito en la carrera profesional. Generalmente obtiene calificaciones de rendimiento de "Excelente".', 'Intelectual', NULL),
    -- Personal (13-20)
    (13, 'Integridad', 'A toda prueba. No toma atajos éticos. Se gana la confianza de los compañeros de trabajo. Pone a la organización por encima del interés propio.', 'Personal', 'HARD'),
    (14, 'Ingenio / Iniciativa', 'Encuentra apasionadamente formas de superación de las barreras que impiden el éxito. Consigue resultados a pesar de la falta de recursos. Va más allá del deber. Muestra predisposición a la acción. Es un "hacedor" orientado a los resultados.', 'Personal', 'FEASIBLE'),
    (15, 'Organización / Planificación', 'Planifica, organiza, programa, es eficiente y organizado, se centra en las prioridades clave.', 'Personal', 'EASY'),
    (16, 'Excelencia', 'Establece un alto nivel de rendimiento para sí mismo y para los demás. Tolera poco la mediocridad. Alto sentido de la responsabilidad.', 'Personal', 'FEASIBLE'),
    (17, 'Independencia', 'Voluntad de adoptar una postura independiente. No se deja influir por la última persona con la que habló.', 'Personal', 'FEASIBLE'),
    (18, 'Manejo del Estrés', 'Estable y tranquilo bajo presión.', 'Personal', 'FEASIBLE'),
    (19, 'Autoconciencia / Retroalimentación', 'Reconoce sus propias fortalezas y debilidades. No está a la defensiva. No racionaliza los errores ni culpa a los demás. Utiliza mecanismos de retroalimentación.', 'Personal', 'EASY'),
    (20, 'Adaptabilidad', 'No es rígido. Afronta eficazmente la complejidad y el cambio.', 'Personal', 'FEASIBLE'),
    -- Interpersonal (21-31)
    (21, 'Primera Impresión', 'Comportamiento profesional. Crea una primera impresión favorable: cuerpo, lenguaje, contacto visual, postura, etc.', 'Interpersonal', 'EASY'),
    (22, 'Simpatía', 'Hace que la gente se sienta cómoda. Muestra inteligencia emocional: cálido, sensible, compasivo, amigable, con sentido del humor y genuino; no arrogante.', 'Interpersonal', 'FEASIBLE'),
    (23, 'Escuchar', 'Sintoniza con precisión las opiniones, sentimientos y necesidades de las personas. Empático. Paciente. Deja hablar a los demás. Escucha activamente.', 'Interpersonal', 'FEASIBLE'),
    (24, 'Orientación al Cliente', 'Controla la satisfacción del cliente (interno o externo). Establece una relación de colaboración con los clientes. Visible y accesible para los clientes.', 'Interpersonal', 'EASY'),
    (25, 'Jugador de Equipo', 'Tiende la mano a sus compañeros. Supera las individualidades. Accesible. Lleva a sus compañeros a hacer lo mejor para la empresa.', 'Interpersonal', 'EASY'),
    (26, 'Asertividad', 'Adopta una postura contundente en los temas, sin ser excesivamente abrasivo.', 'Interpersonal', 'HARD'),
    (27, 'Comunicación Oral', 'Se comunica bien de forma individual en pequeños grupos y al hablar en público. Fluidez y rapidez de movimientos, dominio del idioma: mantiene a la gente informada.', 'Interpersonal', 'EASY'),
    (28, 'Comunicación Escrita', 'Escribe de forma clara, precisa, con documentos organizados, utilizando el vocabulario, la gramática y el uso de las palabras adecuadas.', 'Interpersonal', 'EASY'),
    (29, 'Conocimiento Político', 'Es consciente de los factores políticos y las agendas ocultas, y actúa eficazmente con esa conciencia.', 'Interpersonal', 'EASY'),
    (30, 'Habilidad de Negociación', 'Consigue resultados favorables en las negociaciones de ganar-ganar.', 'Interpersonal', 'FEASIBLE'),
    (31, 'Persuasión', 'Persuasivo en los esfuerzos de cambio y en la transmisión de una visión. Convencer.', 'Interpersonal', 'FEASIBLE'),
    -- Gestión (32-40)
    (32, 'Seleccionando a los Jugadores A', 'Topgrading por medio del reclutamiento y selección de, al menos, el 90% de jugadores A.', 'Gestión', 'EASY'),
    (33, 'Formación / Desarrollo / Desempeño', 'Formación activa y con éxito de personas. Entrena y desarrolla para promoción en puestos en los que tiene éxito. Creador de personas.', 'Gestión', 'EASY'),
    (34, 'Establecimiento de Objetivos', 'Establece objetivos justos y ambiciosos para sí mismo y para los demás. Fomenta la iniciativa.', 'Gestión', 'EASY'),
    (35, 'Empoderamiento', 'Lleva la toma de decisiones al nivel más bajo. Proporciona autoridad y recursos a los subordinados.', 'Gestión', 'EASY'),
    (36, 'Rendimiento / Gestión', 'Fomenta un alto nivel de responsabilidad a través de un proceso justo y duro.', 'Gestión', NULL),
    (37, 'Redistribuidor Jugadores B/C', 'Redistribuye jugadores B/C.', 'Gestión', 'EASY'),
    (38, 'Constructor de Equipos', 'Logra un espíritu de equipo cohesivo y efectivo con el personal. Trata a la persona de manera justa. Acciones de crédito.', 'Gestión', 'FEASIBLE'),  -- assumption, pending confirmation
    (39, 'Diversidad', 'Topgrading de diversidad.', 'Gestión', 'EASY'),
    (40, 'Entrenamiento / Desarrollo / Coaching', 'Forma personas activamente y con éxito. Entrena y desarrolla para la promoción en puestos en los que tiene éxito. Creador de capacidades de personas.', 'Gestión', 'EASY'),
    -- Liderazgo (41-44)
    (41, 'Visión', 'Proporciona una visión y una estrategia clara y creíble.', 'Liderazgo', 'HARD'),
    (42, 'Liderazgo de Cambio', 'Interviene activamente para crear y dinamizar el cambio positivo. Lidera con el ejemplo.', 'Liderazgo', 'FEASIBLE'),
    (43, 'Inspirar a los Seguidores', 'Inspira a la gente a seguir el liderazgo. Minimiza la intimidación. Toma el mando. Motiva pulsando los "botones calientes" de los individuos.', 'Liderazgo', 'HARD'),
    (44, 'Gestión de Conflictos', 'Comprende las fuerzas naturales del conflicto y actúa para prevenirlas o suavizarlas. Trabaja eficazmente en los conflictos para optimizar los resultados. No suprime, ignora o reniega los conflictos.', 'Liderazgo', 'FEASIBLE'),
    -- Motivacional (45-50)
    (45, 'Energía / Impulso', 'Muestra energía, un fuerte deseo de lograr. Un alto nivel de dedicación. Probablemente necesite 60 horas o más a la semana para obtener los resultados esperados.', 'Motivacional', 'HARD'),
    (46, 'Entusiasmo / Pasión', 'Muestra dinamismo. Entusiasmo y una actitud positiva.', 'Motivacional', 'HARD'),
    (47, 'Ambición / Responsabilidad', 'Deseo de crecer en responsabilidad y autoridad.', 'Motivacional', 'HARD'),
    (48, 'Compatibilidad de Necesidades', 'Necesidades que son coherentes con las oportunidades en un futuro previsible.', 'Motivacional', 'FEASIBLE'),
    (49, 'Equilibrio de la Vida', 'Consigue un equilibrio suficiente entre el trabajo, bienestar, las relaciones, la participación en la comunidad, las asociaciones profesionales, las amistades, las aficiones y los intereses.', 'Motivacional', 'FEASIBLE'),
    (50, 'Tenacidad', 'Recompensa constante de la pasión. Esfuerzo por conseguir resultados. Transmite una fuerte necesidad de ganar. Reputación de no rendirse.', 'Motivacional', 'HARD')
) AS v(number, name, definition, category, train);

-- ============================================================
-- Position templates
-- ============================================================
INSERT INTO position_template (code, name) VALUES
    ('ADMINISTRATIVE', 'Administrativa'),
    ('SUPERVISORY',    'Jefatura'),
    ('EXECUTIVE',      'Gerencial');

-- Executive profile: the 29 competencies marked in Hoja2 column A.
-- ADMINISTRATIVE and SUPERVISORY stay empty until the owner defines them.
INSERT INTO position_template_competency (position_template_id, competency_id)
SELECT (SELECT pt.id FROM position_template pt WHERE pt.code = 'EXECUTIVE'), c.id
FROM competency c
WHERE c.number IN (2, 3, 6, 7,                          -- Intelectual
                   13, 14, 15, 16, 17, 20,              -- Personal
                   22, 23, 24, 25, 26, 27, 30, 31,      -- Interpersonal
                   32, 33, 34, 36, 37, 38,              -- Gestión
                   41, 42, 43, 44,                      -- Liderazgo
                   46);                                 -- Motivacional

COMMIT;
-- ROLLBACK;
