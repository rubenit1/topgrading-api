-- V006__competency_questions_seed.sql
-- Las preguntas que trae el archivo `50 competencias.xlsx`.
--
-- ── Lo que el archivo realmente tiene ────────────────────────────────────────
-- La Hoja2 son las 50 competencias con su definición: NO trae preguntas. Las únicas preguntas del
-- archivo están en la Hoja4 — nueve, repetidas dos veces — y pertenecen a **otro set de
-- competencias**, el de un cliente de estaciones de servicio (Productividad, Orientación a
-- Resultados, Comunicación Asertiva, Trabajo Colaborativo, Negociación, Creatividad, Liderazgo,
-- Pensamiento Estratégico, Autodesarrollo). La Hoja3 agrega una pregunta suelta sin competencia.
--
-- Se cargan de todos modos porque son las que hay, mapeadas a la competencia más cercana de las
-- 50. Cinco mapeos son evidentes; cuatro son interpretación y están marcados abajo para que la
-- propietaria los confirme o los mueva.
--
-- ── Correcciones aplicadas ───────────────────────────────────────────────────
-- 1. Ortografía y tildes del original: "asegurarias" → "asegurarías", "utilizarias" →
--    "utilizarías", "motivarias" → "motivarías", "dirigirias" → "dirigirías", "estaciónes" →
--    "estaciones", "como lo haces" → "cómo lo haces", y puntos finales que faltaban.
--
-- 2. Se quitó la referencia a "estación de servicio". Esto no es ortografía y se hace a
--    conciencia: el catálogo es único y global (una sola lista para todas las vacantes), así que
--    una pregunta que nombra una estación de servicio aparecería frente a un candidato a gerente
--    de banco. La pregunta se mantiene íntegra; sólo se generaliza el contexto.
--
-- ── Lo que NO se corrigió, y conviene decidir ────────────────────────────────
-- Cuatro de las nueve están en hipotético ("¿Cómo asegurarías…?") en vez de conductual, que es lo
-- que pide la metodología CIDS ("Cuénteme de una vez en que…"). Una pregunta hipotética mide
-- intención; una conductual mide lo que la persona efectivamente hizo, que es de lo que trata
-- Topgrading. Se dejan como están: reescribirlas es decisión de contenido, no de carga.

BEGIN TRANSACTION;

INSERT INTO competency_question (competency_id, question_text, sort_order)
SELECT c.id, q.question_text, q.sort_order
  FROM (VALUES
    -- ── Mapeos evidentes ──────────────────────────────────────────────────────
    (30, 'Descríbame una situación en la que tuvo que negociar con proveedores o clientes para resolver un conflicto o mejorar condiciones. ¿Qué tácticas utilizó?', 1::smallint),
    (5,  'Descríbame una situación en la que su creatividad ayudó a resolver un problema inesperado.', 1),
    (25, 'En su experiencia, ¿cómo ha trabajado en equipo para resolver un problema operativo complejo?', 1),
    (6,  '¿Qué factores considera al desarrollar estrategias para manejar picos de demanda o situaciones imprevistas?', 1),
    (19, '¿Cómo identifica sus áreas de mejora personal y profesional para seguir desarrollándose en su rol, y cómo lo hace?', 1),

    -- ── Interpretación: confirmar con la propietaria ──────────────────────────
    -- "Productividad" no existe en las 50. La pregunta trata de cómo se mide a sí mismo.
    (36, '¿Cómo mide su propio desempeño en términos de productividad y qué indicadores utiliza para hacer los ajustes necesarios en su trabajo?', 1),
    -- "Orientación a Resultados" → lo más cercano es fijar metas al equipo.
    (34, '¿Cómo se asegura de que el personal a su cargo se enfoque en alcanzar las metas establecidas?', 1),
    -- "Comunicación Asertiva" existe partida en dos: ASERTIVIDAD (26) y COMUNICACIÓN ORAL (27).
    -- La pregunta trata de que las instrucciones se entiendan, que es comunicación oral.
    (27, '¿Qué técnicas utiliza para asegurar que las instrucciones y los procedimientos se entiendan correctamente entre el personal de las distintas áreas?', 1),
    -- "Liderazgo" → la pregunta trata de motivar y sostener el rendimiento del equipo.
    (43, '¿Cómo motiva y dirige a su equipo para mantener altos niveles de rendimiento y cumplimiento?', 1),

    -- ── La pregunta suelta de la Hoja3 ────────────────────────────────────────
    -- Sin competencia asignada en el archivo. Corresponde a FORMACIÓN / DESARROLLO (33) o a
    -- ENTRENAMIENTO / COACHING (40); se coloca en la 33 por hablar del desarrollo del equipo.
    (33, '¿Cómo ha ayudado a su equipo a que se siga formando y desarrollando?', 1)
  ) AS q(number, question_text, sort_order)
  JOIN competency c ON c.number = q.number
 WHERE NOT EXISTS (
   SELECT 1 FROM competency_question existing
    WHERE existing.competency_id = c.id
      AND existing.question_text = q.question_text
 );

COMMIT;
-- ROLLBACK;
