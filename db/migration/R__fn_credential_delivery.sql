-- R__fn_credential_delivery.sql
-- Cierra el registro de una entrega de credenciales con su resultado real.
--
-- Actualiza la última fila del usuario, no una por id, porque las funciones que la insertan
-- (`fn_candidate_create`, `fn_candidate_enrol`, `fn_auth_admin_reset_password`) no devuelven ese
-- id y cambiar sus firmas obligaría a un DROP de cada una. El envío ocurre inmediatamente después
-- de la inserción, dentro de la misma petición, así que "la última de este usuario" es la que se
-- acaba de crear. Se toma con FOR NO KEY UPDATE para que dos reenvíos simultáneos no cierren la
-- misma fila dos veces mientras la otra queda sin resolver.
--
-- Error codes returned: none. Cerrar el registro nunca debe hacer fallar la petición: la
-- credencial ya existe y el correo ya se intentó. Si no hay fila que actualizar, no pasa nada.

CREATE OR REPLACE FUNCTION fn_credential_delivery_record_outcome(
    p_app_user_id  integer,
    p_ok           boolean,
    p_attempts     smallint,
    p_error        text DEFAULT NULL
)
RETURNS void
LANGUAGE plpgsql
AS $$
DECLARE
    v_id integer;
BEGIN
    SELECT id INTO v_id
      FROM credential_delivery
     WHERE app_user_id = p_app_user_id
       AND delivered_at IS NULL
       AND failed_at IS NULL
     ORDER BY id DESC
     LIMIT 1
       FOR NO KEY UPDATE;

    IF v_id IS NULL THEN
        RETURN;
    END IF;

    UPDATE credential_delivery
       SET delivered_at  = CASE WHEN p_ok THEN now() ELSE NULL END,
           failed_at     = CASE WHEN p_ok THEN NULL ELSE now() END,
           -- El texto del error se guarda recortado y nunca lleva la contraseña: lo que llega acá
           -- es el mensaje de la excepción de SMTP, no el cuerpo del mensaje.
           last_error    = CASE WHEN p_ok THEN NULL ELSE left(p_error, 500) END,
           attempt_count = GREATEST(p_attempts, 1)
     WHERE id = v_id;
END;
$$;

-- Misma operación desde el id de candidato, que es lo único que tiene a mano el reenvío. Existe
-- para no exponer el id de cuenta en un DTO que viaja al cliente sólo para poder cerrar un
-- registro interno, y para que el controlador no consulte tablas: en producción no hay SQL crudo.
CREATE OR REPLACE FUNCTION fn_credential_delivery_record_outcome_by_candidate(
    p_candidate_id integer,
    p_ok           boolean,
    p_attempts     smallint,
    p_error        text DEFAULT NULL
)
RETURNS void
LANGUAGE plpgsql
AS $$
DECLARE
    v_user_id integer;
BEGIN
    SELECT app_user_id INTO v_user_id FROM candidate WHERE id = p_candidate_id;

    IF v_user_id IS NULL THEN
        RETURN;
    END IF;

    PERFORM fn_credential_delivery_record_outcome(v_user_id, p_ok, p_attempts, p_error);
END;
$$;
