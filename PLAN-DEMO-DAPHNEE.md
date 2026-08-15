# Plan — lo que salió de la demo con Daphnee (13/08/2026)

**Estado: PLAN, NO EJECUTADO.**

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

## B-2 · El correo de invitación no llegó

En la demo no llegó a `rubperz145@gmail.com` ni a `estuardo12ps@gmail.com`, **ni al spam** (`9:06:38`).
A Daphnee sí le había llegado rápido. En la llamada se dijo *"variable, metí mal aquí con este"*.

**No lo diagnostiqué**: el servicio SMTP está configurado con secreto en App Service y el envío hoy
funciona localmente. Antes de tocar código:

1. Revisar los registros de la API en producción y buscar
   `Failed to send initial candidate credentials email` — el `catch` de `CandidateController.Create`
   lo registra como *warning*, así que el correo pudo fallar en silencio mientras el endpoint
   respondía bien. **Ese log es la primera parada.**
2. Confirmar si el fallo era consecuencia de B-1: si la excepción cortaba antes del envío en algunos
   caminos.
3. Sólo si sigue: revisar SPF y DKIM del dominio remitente, y si Google está rechazando por
   reputación.

**Reportá qué encontraste antes de cambiar nada.** Puede que ya esté resuelto.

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

Lo único pendiente de confirmar es si queda **obligatoria u opcional** — está preguntado a Daphnee.
Construilo de modo que cambiar eso sea una línea, no un rediseño.

Requisitos técnicos, que no son opcionales:

- Almacenamiento fuera de la base: la foto no va como `bytea` en una fila que se lee en cada
  listado. Blob storage con URL firmada de vida corta.
- Límite de tamaño y de tipo (`image/jpeg`, `image/png`), y recorte a un tamaño fijo en el servidor.
  Un archivo de 8 MB desde un teléfono es lo normal, no la excepción.
- El consentimiento de la foto va junto al resto, en `ConsentStep`, con su razón: *"para que la
  reclutadora lo reconozca"*.

---

## F-3 · Términos y condiciones

Pedido por el usuario, sin más detalle en la transcripción. **Necesita definición antes de
planificarse**, y son tres preguntas:

1. **¿Quién los acepta?** ¿Sólo el candidato, o también el personal al crear su cuenta?
2. **¿Dónde?** El candidato ya acepta un consentimiento de datos en `ConsentStep`
   (`consent_accepted_at` en `application`). ¿Los términos son otra cosa, o se suman a esa pantalla?
3. **¿Quién redacta el texto?** No lo escribe quien implementa. Es un documento legal y lo provee
   Assertive.

Lo que sí se puede afirmar del diseño: si son términos con valor legal, hay que guardar **qué
versión** se aceptó y **cuándo**, no un booleano. Un `terms_version` más su fecha. Un "aceptó: sí"
no sirve el día que el texto cambie.

---

## C-2 · Catálogo de puestos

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

## C-3 · Catálogo de preguntas, y su PDF aparte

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
