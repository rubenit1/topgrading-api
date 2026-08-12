-- V005__rating_colour_contrast.sql
-- Tres colores de la escala de desempeño no alcanzaban el contraste mínimo con NINGUNA tinta.
--
-- El código de la calificación (5..1, I) va impreso sobre su color en la banda del Snapshot y en
-- el selector del formulario del candidato, y ese Snapshot termina impreso en una hoja que recibe
-- una empresa cliente. Un 4 ilegible sobre verde no se puede preguntar a nadie.
--
-- Contraste medido (WCAG 2.2, texto normal exige 4.5:1), tomando la mejor de las dos tintas:
--   '4' Muy Bueno          #66A82C  3.98  ->  #4B7C21  4.83
--   '2' Regular            #E0701A  3.59  ->  #B35A15  4.62
--   'I' Sin Información    #9AA0A6  4.39  ->  #6C737A  4.64
--
-- Se conserva el tono de cada uno: siguen siendo el verde, el naranja y el gris de la escala,
-- sólo más oscuros. Los otros tres ('5', '3', '1') ya cumplían y no se tocan.

BEGIN TRANSACTION;

UPDATE supervisor_rating SET color_hex = '#4B7C21' WHERE code = '4';
UPDATE supervisor_rating SET color_hex = '#B35A15' WHERE code = '2';
UPDATE supervisor_rating SET color_hex = '#6C737A' WHERE code = 'I';

COMMIT;
-- ROLLBACK;
