# Plan — lo que salió de la demo con Daphnee (13/08/2026)

**Estado: B-1, B-2, C-1 y F-1 CERRADOS y verificados en producción el 16/08/2026. El resto sigue
siendo plan no ejecutado.**

Prueba de cierre de B-1 y B-2, hecha contra producción por la interfaz real, con los datos exactos de
la demo (`3003541690101`, `estuardo12ps@gmail.com`):

| | |
|---|---|
| `POST /api/candidate/create` | **200** (antes 500) |
| `candidate` 4 / `app_user` 8 | `estuardo12ps@gmail.com` |
| `credential_delivery` | 02:39:49 |
| `audit_event` | `CANDIDATE_CREATED` id 186, 02:39:50 |
| Correo | **recibido**, confirmado por el usuario |

Ese `CANDIDATE_CREATED` es el primero que existe en toda la historia de esa base, y es la prueba: la
escritura de auditoría va **después** del `await` que manda el correo, así que su existencia
demuestra que esa línea se ejecutó sin lanzar. Su ausencia era la firma del bug.

**El correo nunca estuvo roto.** Era el mismo B-1 visto desde otro ángulo.

Origen: `../Topgrading/assertive-requerimientos.md`, transcripción de la demo. Los tiempos entre
paréntesis remiten a esa transcripción.

**Orden**: los dos bugs primero. B-1 tiene la causa ya diagnosticada y reproducida; no hace falta
investigar, sólo aplicar.

---

## B-1 · `POST /candidate/create` devuelve 500 y aun así crea al candidato

**Reproducido** con los datos exactos de la demo: DPI `3003541690101`, nombre *Ruben Estuardo Perez
Sosa*, con `rubperz145@gmail.com` y con `estuardo12ps@gmail.com`. **500 en los dos casos.** No es el
correo repetido, no es el DPI (ese número es válido: 141 mod 11 = 9) y no es la auditoría.

**La causa, del log del servidor:**

```
System.InvalidOperationException: A parameterless default constructor or one matching signature
(System.String message, System.Int32 code, System.Int32 candidate_id, System.Int32 app_user_id,
System.Boolean credentials_needed) is required for
Topgrading.Api.Repositories.EnrolRow materialization
```

`CandidateRepo.CreateAsync` (línea 63) materializa el resultado de `fn_candidate_create` en
`EnrolRow`, que es un **registro posicional de seis campos**:

```csharp
public sealed record EnrolRow(
    string? Message, int? Code, int? CandidateId, int? ApplicationId,
    int? AppUserId, bool CredentialsNeeded);
```

Pero `fn_candidate_create` devuelve **cinco columnas**: `message, code, candidate_id, app_user_id,
credentials_needed`. **No devuelve `application_id`, y con razón**: dar de alta a alguien en el
banco de talentos no crea ninguna postulación.

Un registro posicional no tiene constructor sin parámetros, así que Dapper no puede construirlo y
lanza. **Y la excepción ocurre después de que la función SQL ya confirmó su transacción** — por eso
el candidato queda creado y la pantalla muestra un error. Es exactamente el síntoma reportado:
*"sí lo creó pero dio el error y al regresar estaba creado"*.

**El arreglo.** Un tipo propio para esta función, no reusar el de enrolamiento — reusarlo es lo que
causó el fallo:

```csharp
/// Lo que devuelve `fn_candidate_create`. Tiene su propio tipo porque son dos operaciones
/// distintas: el alta en el banco de talentos no crea postulación, así que no hay application_id.
public sealed record CreateCandidateRow(
    string? Message, int? Code, int? CandidateId, int? AppUserId, bool CredentialsNeeded);
```

Y `CreateAsync` devuelve ese tipo. `CandidateController.Create` sólo lee `Message`, `Code`,
`CandidateId` y `CredentialsNeeded`, así que no cambia.

**Por qué los 392 tests no lo atraparon: no existe ni un test de `/candidate/create`.** El endpoint
entero está sin cobertura. Verificado con `grep -rn "candidate/create" Topgrading.Api.Tests/` — cero
resultados.

**Criterio de aceptación.** Un test de integración que cree un candidato por ese endpoint y afirme
**200**, que devuelve el id, y que la fila existe en `candidate` — aserción contra la tabla. Otro que
repita el mismo DPI y afirme `40901`. Y uno que afirme que quedó el evento en `audit_event`.
Comprobalo rompiendo: dejá `EnrolRow` en `CreateAsync` y confirmá que el test falla con 500.

---

## B-2 · El correo de invitación no llegó — RESUELTO: era B-1

**Investigado en producción el 15/08/2026. No es un problema de correo. Es el mismo B-1.**

La evidencia, de la base de producción:

| Hora (14/08) | `credential_delivery` | `audit_event` |
|---|---|---|
| 02:26:26 | id 3, `app_user` 7 | **ninguno** |
| 02:27:57 | id 4 | `CREDENTIALS_RESENT` |
| 02:28:50 | id 5 | `CREDENTIALS_RESENT` |

**No existe ni un solo `CANDIDATE_CREATED` en toda la auditoría de producción.** A las 02:26:26 la
función SQL confirmó su transacción —candidato, cuenta y fila de entrega— y Dapper reventó al
materializar. El `await _email.SendCandidateCredentialsAsync(...)` de `CandidateController.Create`
está **después** de esa línea, igual que la escritura de auditoría: ninguno de los dos llegó a
ejecutarse. A las 02:26:29 y 02:26:34 la auditoría registra la búsqueda y la vista del candidato 3,
que es exactamente el *"al regresar estaba creado"* reportado.

Descartado todo lo demás, con verificación:

- **Configuración SMTP**: correcta y presente desde el 13/08 04:18, veintidós horas antes de los
  intentos. Gmail Workspace, `smtp.gmail.com:587`, contraseña de aplicación de 16 caracteres.
- **Entregabilidad del dominio**: `assertiveselectiongt.com` tiene MX a Google, SPF
  `include:_spf.google.com`, DKIM publicado en el selector `google` y DMARC en `p=quarantine`. Un
  correo de esa cuenta sale alineado en SPF y DKIM. El dominio no es el problema.
- **Firmas de las funciones en producción**: `fn_candidate_enrol` devuelve 6 columnas y
  `fn_candidate_create` devuelve 5. Por eso el mismo `EnrolRow` funcionaba en el enrolamiento —el
  camino por el que a Daphnee sí le llegó el correo— y fallaba en la creación.

**Dos defectos reales que esto sí destapa, y que hay que arreglar:**

1. **`credential_delivery` no registra entregas, registra intenciones.** La fila se escribe dentro
   de la función SQL, antes de que el controlador intente enviar. Una fila ahí no prueba que el
   correo saliera: las tres del 14/08 existen y al menos una corresponde a un envío que nunca
   ocurrió. O la tabla se escribe después del envío, o gana una columna de resultado. Como está, el
   nombre miente.
2. **La excepción de envío se traga como `LogWarning`** y los registros de App Service no retienen
   nada: al buscarlos quedaban dos líneas de aplicación en total. Un fallo de correo hoy es
   invisible. Necesita quedar en `credential_delivery` con su error, no sólo en un log que se pierde.

**Limpieza hecha en producción (15/08)**: el candidato 3 / `app_user` 7 con DPI `3003541690101` y
correo `estuardo12ps@gmail.com` bloqueaba cualquier reintento con `40901`. Borrado en transacción
junto con su postulación vacía y sus tres filas de entrega — no tenía formulario, trabajos,
respuestas ni auditoría propia. Verificado a cero.

---

## C-1 · El umbral de "se están tardando" baja a 3 días

Decisión de Daphnee, explícita (`8:59:27`). Hoy son 7:
`topgrading-web/app/(app)/page.tsx:27`, constante `SEVEN_DAYS_MS`, usada en la línea 104 y con el
texto *"Candidatos con más de 7 días sin enviar el formulario"* en la 212.

Renombrá la constante — `SEVEN_DAYS_MS` con valor de 3 días es peor que no tener constante — y
actualizá el texto visible.

---

## F-1 · Pretensión salarial del candidato

**En la llamada se le dijo a Daphnee que ya existía (`9:16:14`). No existe**: no hay ningún campo de
pretensión salarial en la base ni en el formulario. Verificado por búsqueda en los dos repos.

Es un dato **de la postulación**, no de la persona: la pretensión cambia entre procesos y con el
tiempo. Va en `application`, no en `candidate`.

- Columna nueva, migración versionada: `salary_expectation numeric(12,2) NULL`. `numeric`, nunca
  `float` ni `money` — es la regla del proyecto para dinero.
- Lo llena el candidato en su formulario. **Decidí con el usuario si es obligatorio**: un campo
  obligatorio más en un formulario donde el abandono significa que no hay proceso no es gratis.
- Aparece en el Snapshot. Daphnee lo confirmó (`9:15:59`), y el usuario confirmó que sí va en el
  Snapshot.

**Criterio de aceptación.** Un test que guarde la pretensión y la lea de vuelta; y el PDF generado
mostrándola. Formato en quetzales con separador de miles, como el resto de los salarios.

---

## F-2 · Foto del candidato

Pedida por Daphnee (`9:21:02`–`9:21:33`): la sube el candidato al llenar el formulario, es
**obligatoria**, y se ve en el Snapshot.

**Decidido: se implementa.** El usuario planteó los reparos y resolvió seguir adelante. Quedan
anotados por si más adelante se quiere revisar, no como bloqueo: una foto obligatoria añade fricción
en un formulario que se llena desde el teléfono y donde el abandono significa que no hay proceso;
una foto en un documento de selección puede introducir sesgo en una decisión de contratación; y es
un dato personal sensible.

**Es OPCIONAL. Decidido por el usuario el 16/08/2026.** Daphnee la pidió obligatoria; se resolvió que
no. Esto no es un detalle de configuración, cambia el diseño de la pantalla:

- El paso **no bloquea** el avance del formulario. Nada de deshabilitar "Siguiente" mientras no haya
  foto, ni marcarla en rojo, ni contarla como campo faltante en el resumen previo al envío.
- La etiqueta dice **"Fotografía (opcional)"**. Una etiqueta sin la palabra "opcional" en un
  formulario donde todo lo demás es obligatorio se lee como obligatoria.
- No pedirla dos veces. Un formulario que insiste después de que la persona siguió de largo está
  convirtiendo lo opcional en obligatorio por desgaste.
- El informe se maqueta para **funcionar sin foto**, no para dejar un hueco gris con una silueta.
  Como la mayoría de los candidatos no la va a subir, el caso sin foto es el normal y es el que hay
  que ver bien; el caso con foto es la excepción. Diseñalo en ese orden.

Aun así construilo de modo que volverla obligatoria sea una línea, no un rediseño.

**Almacenamiento: local, decidido por el usuario.** No se contrata Blob Storage por ahora. La foto se
guarda en disco del App Service, bajo el directorio persistente (`/home/...`, que es el único que
sobrevive a un reinicio — `/tmp` no), y la base guarda **la ruta relativa y nada más**. La foto no va
como `bytea`: una columna binaria en `candidate` se lee entera en cada listado que traiga esa fila.

Esto trae una consecuencia que hay que dejar escrita y no descubrir después: **el disco del App
Service no es un respaldo**. Si el plan se escala, se recrea o se cambia de región, las fotos se
pierden. Es aceptable para el piloto y se anota como deuda; el día que se migre a Blob Storage, lo
único que debe cambiar es la implementación de la interfaz de almacenamiento. **Por eso el acceso al
archivo va detrás de una interfaz** (`IPhotoStorage` o equivalente) con una implementación local hoy,
no con llamadas a `File.*` repartidas por el código.

Requisitos técnicos, que no son opcionales:

- **La foto no se sirve como archivo estático.** Es un dato personal de un candidato: se entrega por
  un endpoint autenticado que verifica que quien pide sea el propio candidato o personal, con la
  misma precedencia de errores del proyecto (ajeno → 404). Una carpeta pública indexable con fotos de
  candidatos es una filtración, no una optimización.
- El nombre del archivo lo genera el servidor (un GUID), nunca el cliente. Un nombre de archivo que
  llega del navegador es la vía clásica de escritura fuera del directorio previsto.
- Límite de tamaño y de tipo (`image/jpeg`, `image/png`), validando **el contenido real**, no la
  extensión ni el `Content-Type` que manda el cliente. Recorte a un tamaño fijo en el servidor: un
  archivo de 8 MB desde un teléfono es lo normal, no la excepción.
- El consentimiento de la foto va junto al resto, en `ConsentStep`, con su razón: *"para que la
  reclutadora lo reconozca"*.
- Borrar al candidato debe borrar su foto. Un archivo huérfano con la cara de alguien que pidió que
  lo borraran es el problema legal que la funcionalidad entera arrastra.

---

## F-3 · Términos y condiciones

**Decidido: texto genérico propio, con referencia a Guatemala.** No se espera a un abogado para
construir la funcionalidad.

**Aviso que hay que tomar en serio, no una fórmula**: lo que sigue es un borrador razonable escrito
por un ingeniero, no asesoría legal. Sirve para el piloto. Antes de usarlo con clientes que paguen,
que lo revise un abogado guatemalteco. Que el texto viva versionado es justamente lo que hace barato
reemplazarlo ese día.

**Marco de referencia.** Guatemala no tiene una ley general de protección de datos personales
equivalente al RGPD. Lo aplicable es el derecho constitucional de acceso a los datos propios y su
corrección (Constitución, artículo 31), y la Ley de Acceso a la Información Pública (Decreto
57-2008), que define *datos personales* y *datos sensibles* y exige **consentimiento expreso del
titular** para difundirlos o transferirlos. De ahí salen las tres obligaciones que el texto debe
cumplir: decir qué datos se recogen, para qué, y a quién se entregan; pedir consentimiento explícito
para entregarlos a la empresa contratante; y dar una vía real para consultarlos, corregirlos y
pedir su eliminación.

### Modelo de datos

Un booleano no sirve. Hay que poder responder *"¿qué aceptó exactamente esta persona, y cuándo?"*
un año después, cuando el texto ya cambió dos veces.

- Tabla `terms_version` — el catálogo de textos: `id`, `version` (única), `body text`,
  `published_at timestamptz`, `active`. **Una versión publicada nunca se edita**, misma regla que
  una migración aplicada: si el texto cambia, es una versión nueva.
- En `application`: `terms_version_id` más `terms_accepted_at timestamptz`. Va en la postulación, no
  en `candidate`, por la misma razón que la pretensión salarial: se acepta por proceso, y entre un
  proceso y el siguiente el texto pudo cambiar.
- Se acepta junto al consentimiento de datos que ya existe en `ConsentStep`, en la misma pantalla y
  con casillas separadas: son dos cosas distintas y consentir una no es consentir la otra. **Ninguna
  casilla viene marcada de fábrica** — un consentimiento premarcado no es consentimiento.
- El texto se muestra completo y desplazable en la pantalla, no detrás de un enlace que nadie abre.

### Alcance

Los acepta **el candidato**. El personal de Assertive no: su relación es un contrato laboral o de
servicios, no un consentimiento de tratamiento de datos, y mezclar las dos cosas confunde ambas.

### Borrador del texto

Va como `V0xx__terms_version_seed.sql`, versión `1.0`. Redactado en segunda persona, sin jerga:

> **Términos, condiciones y aviso de privacidad**
>
> **Quiénes somos.** Assertive Selection presta servicios de reclutamiento y selección de personal en
> Guatemala. Esta plataforma es la herramienta con la que gestionamos tu participación en un proceso
> de selección.
>
> **Qué información recogemos.** Tus datos de identificación y contacto, tu historial académico y
> laboral, tus expectativas salariales, tus respuestas a las preguntas del formulario y, si decidís
> proporcionarla, tu fotografía. También registramos cuándo entrás a la plataforma y qué acciones
> realizás, para poder resolver problemas y detectar usos indebidos.
>
> **Para qué la usamos.** Únicamente para evaluar tu candidatura y presentarte ante la empresa que
> nos contrató para cubrir la vacante. No vendemos tu información, no la usamos para publicidad y no
> la compartimos con terceros distintos de esa empresa.
>
> **Con quién la compartimos.** Con la empresa contratante para la vacante a la que aplicás, en forma
> de un informe de candidatura. Tu documento de identificación no forma parte de ese informe. Si
> aplicás a otra vacante, tu información se comparte con esa otra empresa y no antes.
>
> **Verificación de referencias.** Como parte del proceso podemos contactar a las personas que
> indicaste como referencias o a tus empleadores anteriores para confirmar la información que nos
> diste. Al aceptar estos términos nos autorizás a hacerlo.
>
> **Cuánto tiempo la conservamos.** Mientras dure el proceso de selección y hasta [PLAZO] después de
> que concluya, para poder considerarte en futuras vacantes. Podés pedirnos que la eliminemos antes.
>
> **Tus derechos.** Podés pedirnos en cualquier momento que te mostremos la información que tenemos
> sobre vos, que corrijamos lo que esté equivocado o que la eliminemos, escribiendo a [CORREO DE
> CONTACTO]. Responderemos dentro de [PLAZO] días hábiles. Eliminar tu información implica retirarte
> de los procesos en curso.
>
> **Tu responsabilidad.** La información que proporcionás debe ser verdadera. Los datos falsos son
> causa de exclusión del proceso y, si ya te contrataron, pueden tener consecuencias con tu empleador.
>
> **Tus credenciales.** El usuario y la contraseña que te enviamos son personales. No los compartás.
> Si creés que alguien más tiene acceso a tu cuenta, avisanos.
>
> **Cambios.** Si actualizamos estos términos, te pediremos que aceptés la versión nueva la próxima
> vez que ingresés. La versión que aceptaste queda registrada con su fecha.
>
> **Ley aplicable.** Estos términos se rigen por las leyes de la República de Guatemala.

Los corchetes son los cuatro huecos que sólo Assertive puede llenar: el plazo de conservación, el
correo de contacto, el plazo de respuesta y la razón social exacta. **Que queden como corchetes en el
código es correcto** — un valor inventado ahí es peor que un hueco visible.

### Criterio de aceptación

Un test que compruebe que una postulación no puede enviarse sin `terms_version_id` y
`terms_accepted_at`; otro que compruebe que publicar una versión nueva **no altera** lo que aceptaron
las postulaciones anteriores; y uno que verifique que el informe que se entrega al cliente no incluye
el documento de identificación, que es lo que el propio texto promete.

---

## C-2 · Catálogo de puestos — PENDIENTE, NO CONSTRUIR TODAVÍA

**Bloqueado por decisión del usuario (15/08).** Espera la lista de puestos de Daphnee. Lo que sigue
queda como análisis para cuando llegue; nadie lo implementa antes.

Hoy `position_name` es texto libre `varchar(200)` en `vacancy` y en `job`. Por eso
*"Gerente de Operaciones"* y *"Gerente de operaciones"* son dos cosas distintas y los reportes no
pueden agrupar por puesto — que es justo lo que se pidió en la demo (`9:02:49`).

**No confundir con `position_template`**, que es el perfil de competencias (Administrativa,
Jefatura, Gerencial). Son cosas distintas: el puesto es *"Gerente de Operaciones"*, el perfil es
*"Gerencial"*.

Entidad nueva `position`, con el patrón `fn_crud_position`, administrable desde Catálogos. La
vacante pasa a referenciarla. **Preguntá qué se hace con las vacantes existentes**: migrar los
nombres actuales a filas del catálogo es lo razonable, pero es decisión del usuario.

---

## C-3 · Catálogo de preguntas, y su PDF aparte — PENDIENTE, NO CONSTRUIR TODAVÍA

**Bloqueado por decisión del usuario (15/08).** Espera el catálogo de preguntas de Daphnee, y con él
la respuesta a la ambigüedad de abajo. Lo que sigue queda como análisis.

Dos cosas distintas que en la demo se hablaron juntas.

**El catálogo** (`9:14:30`–`9:14:59`): centralizado, para no acabar con cinco versiones de la misma
pregunta y poder cuantificarlas. **Antes de construir nada hay que aclarar una ambigüedad**: el
sistema ya tiene un banco de preguntas por competencia (tabla `competency_question`, administrable
desde Catálogos). ¿El catálogo pedido es ése, o uno nuevo e independiente de las competencias?
**Son dos implementaciones distintas y no hay que asumir.**

**El PDF aparte** (`9:13:25`): Daphnee fue explícita en que el Snapshot queda como está y las
preguntas con sus respuestas van en **otro documento**, que sí quiere compartir con el cliente.
Se construye como el resto: una ruta imprimible bajo `app/hoja/` y su endpoint en `app/descargar/`,
reusando `printSheet`.

---

## Lo que depende de Daphnee y bloquea

- El catálogo de preguntas (C-3).
- La lista de puestos (C-2).
- Las preguntas de seguimiento a 90 días — funcionalidad no planificada todavía.
- El texto de términos y condiciones (F-3).
- Confirmación por escrito de la foto obligatoria (F-2).

---

## Verificación y reporte

```bash
dotnet build && dotnet test
npx tsc --noEmit; echo "tsc exit=$?"
npx vitest run
npm run build
```

Salida literal, `git status --short`, y el enlace a GitHub Actions en verde. Cada test nuevo se
rompe a propósito y se confirma que falla.

**Y una regla que este plan hace evidente**: un endpoint sin test de integración es un endpoint sin
verificar. `/candidate/create` pasó a producción con 392 tests en verde y falla en su primer uso
real.
