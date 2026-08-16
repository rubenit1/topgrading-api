-- V017__credential_delivery_outcome.sql
-- `credential_delivery` registraba intenciones y se llamaba entregas.
--
-- La fila se escribe dentro de la función SQL, antes de que el controlador intente enviar el
-- correo. Una fila ahí sólo prueba que se generó la credencial. Quedó demostrado el 15/08: tres
-- filas para el mismo usuario, y al menos una correspondía a un envío que nunca ocurrió porque la
-- excepción de materialización cortaba antes de llegar a la línea del envío.
--
-- La fila SIGUE naciendo al intentar, y eso es deliberado: `fn_auth_resend_credentials` limita los
-- reenvíos contando filas de los últimos 15 minutos. Si sólo se escribiera al entregar con éxito,
-- un correo que falla dejaría reintentar sin tope. Lo que cambia es que ahora la fila dice cómo
-- terminó.
--
-- Los tres estados quedan distinguibles:
--   delivered_at NOT NULL                  entregada al servidor de correo
--   failed_at    NOT NULL + last_error     falló, y por qué
--   ambos NULL                             el intento nunca llegó a resolverse: el proceso murió
--                                          entre la escritura y el envío. Es el estado que hoy era
--                                          indistinguible del éxito.
--
-- Error codes returned: none. Pure DDL.

BEGIN;

ALTER TABLE credential_delivery
    ADD COLUMN delivered_at  timestamptz NULL,
    ADD COLUMN failed_at     timestamptz NULL,
    ADD COLUMN last_error    text        NULL,
    ADD COLUMN attempt_count smallint    NOT NULL DEFAULT 0;

-- Un intento no puede haber terminado bien y mal a la vez.
ALTER TABLE credential_delivery
    ADD CONSTRAINT ck_credential_delivery_outcome
    CHECK (delivered_at IS NULL OR failed_at IS NULL);

-- Para la pregunta que hoy no se puede responder: qué credenciales nunca llegaron.
CREATE INDEX ix_credential_delivery_unresolved
    ON credential_delivery (sent_at DESC)
 WHERE delivered_at IS NULL;

-- Las filas anteriores a esta migración quedan con los tres campos en NULL, que es la verdad: de
-- ellas no se sabe si el correo salió. No se inventa un delivered_at hacia atrás.

COMMIT;

-- ROLLBACK;
