-- V014__terms_version.sql
-- Terms and conditions with immutable versions and acceptance audit per application.

CREATE TABLE terms_version (
    id           smallserial PRIMARY KEY,
    version      varchar(20) NOT NULL UNIQUE,
    title        varchar(200) NOT NULL,
    body         text NOT NULL,
    published_at timestamptz NOT NULL DEFAULT now(),
    active       boolean NOT NULL DEFAULT true
);

-- Seed initial version 1.0 (corchetes exactos según PLAN-DEMO-DAPHNEE.md)
INSERT INTO terms_version (version, title, body, active)
VALUES (
    '1.0',
    'Términos, condiciones y aviso de privacidad',
    'Quiénes somos. Assertive Selection presta servicios de reclutamiento y selección de personal en Guatemala. Esta plataforma es la herramienta con la que gestionamos tu participación en un proceso de selección.

Qué información recogemos. Tus datos de identificación y contacto, tu historial académico y laboral, tus expectativas salariales, tus respuestas a las preguntas del formulario y, si decidís proporcionarla, tu fotografía. También registramos cuándo entrás a la plataforma y qué acciones realizás, para poder resolver problemas y detectar usos indebidos.

Para qué la usamos. Únicamente para evaluar tu candidatura y presentarte ante la empresa que nos contrató para cubrir la vacante. No vendemos tu información, no la usamos para publicidad y no la compartimos con terceros distintos de esa empresa.

Con quién la compartimos. Con la empresa contratante para la vacante a la que aplicás, en forma de un informe de candidatura. Tu documento de identificación no forma parte de ese informe. Si aplicás a otra vacante, tu información se comparte con esa otra empresa y no antes.

Verificación de referencias. Como parte del proceso podemos contactar a las personas que indicaste como referencias o a tus empleadores anteriores para confirmar la información que nos diste. Al aceptar estos términos nos autorizás a hacerlo.

Cuánto tiempo la conservamos. Mientras dure el proceso de selección y hasta [PLAZO] después de que concluya, para poder considerarte en futuras vacantes. Podés pedirnos que la eliminemos antes.

Tus derechos. Podés pedirnos en cualquier momento que te mostremos la información que tenemos sobre vos, que corrijamos lo que esté equivocado o que la eliminemos, escribiendo a [CORREO DE CONTACTO]. Responderemos dentro de [PLAZO] días hábiles. Eliminar tu información implica retirarte de los procesos en curso.

Tu responsabilidad. La información que proporcionás debe ser verdadera. Los datos falsos son causa de exclusión del proceso y, si ya te contrataron, pueden tener consecuencias con tu empleador.

Tus credenciales. El usuario y la contraseña que te enviamos son personales. No los compartás. Si creés que alguien más tiene acceso a tu cuenta, avisanos.

Cambios. Si actualizamos estos términos, te pediremos que aceptés la versión nueva la próxima vez que ingresés. La versión que aceptaste queda registrada con su fecha.

Ley aplicable. Estos términos se rigen por las leyes de la República de Guatemala.',
    true
);

ALTER TABLE application
    ADD COLUMN terms_version_id smallint NULL REFERENCES terms_version(id),
    ADD COLUMN terms_accepted_at timestamptz NULL;
