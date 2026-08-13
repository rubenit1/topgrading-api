# Plan de API — los datos que el tablero necesita

**Estado: PLAN, NO EJECUTADO.** Escrito el 2026-08-13.

Este documento es la especificación completa. No hay nada que decidir aquí: si algo te parece
ambiguo, preguntá antes de inventar.

---

## 1. Por qué

El tablero de `topgrading-web` se rediseña como **cola de trabajo**: responde "¿qué me toca hoy?"
en vez de "¿cuántos hay?". Va acotado a los procesos de quien mira, con un cambio a "todo el
equipo". Tres secciones:

```
Buenos días, Marta
4 esperan evaluación · 12 sin enviar · 7 vacantes abiertas

ESPERAN TU EVALUACIÓN                        4
  Ana Lucía Morales   Gerente de Op.   envió hace 2 días   →

SE ESTÁN TARDANDO                            3
  Luis Morales        Jefe de Planta   invitado hace 9 días

CONVIENE REVISAR EN LA ENTREVISTA           1 de 7
  Ana Lucía Morales   brecha de 1a 3m · salario a la baja
```

**La API de hoy no puede alimentar eso.** `/dashboard` y `/dashboard/flagged` no aceptan filtro por
reclutadora; para "esperan tu evaluación" y "se están tardando" existen los conteos y no las listas;
y `/application` filtra por candidato, vacante y estado, pero no por reclutadora ni por si ya se
envió el formulario.

**La pantalla no se puede construir hasta que esto exista.** Es el único trabajo pendiente.

---

## 2. Reglas de este repo — leelas antes de escribir

De `../Topgrading/CLAUDE.md` y `ARQUITECTURA.md`. No las contradigas sin avisar.

**Datos**
- Una función `fn_crud_<entidad>` por entidad, con parámetro `option` (C/R/I/U/D). Se invoca con
  `SELECT * FROM ...` y `CommandType.Text`. **No son stored procedures**: en PostgreSQL una función
  que devuelve filas se llama con `SELECT`, y eso *es* el equivalente.
- **Cero SQL crudo en `Repositories/`, `Services/` y `Controllers/`.** Un `SELECT` sobre una tabla
  dentro de `Topgrading.Api/` es hallazgo de revisión. En los tests sí, y es lo preferido.
- Migraciones con Flyway. Las funciones son repetibles (`R__fn_*.sql`) y **se editan en su sitio**;
  las versionadas (`V0nn__*.sql`) aplicadas nunca se editan.
- BD en `snake_case`, tablas en singular, `timestamptz` siempre.

**Errores**
- Cada archivo `R__fn_*.sql` documenta en su cabecera los códigos que puede devolver. Un código no
  documentado es un bug.
- **No inventes códigos.** La fuente de verdad es `Helpers/ErrorCode.cs`; agregar uno exige
  registrarlo ahí y en la tabla del §10 de `ARQUITECTURA.md`. **Este trabajo no debería necesitar
  ninguno nuevo**: son lecturas.
- `42201` es un cajón de más de diez reglas. No lo uses para nada nuevo.

**No funcionales**
- **Todo listado pagina** (`page`/`pageSize`, default 20, máx 100), sin excepciones. Y devuelve el
  total: hoy sólo `dashboard/flagged` lo hace, y por eso el frontend trunca en silencio en todas las
  demás pantallas.

**Seguridad**
- Todo el tablero es `AuthPolicy.Staff`. **`recruiterId` es un filtro, no un control de acceso**: la
  base es compartida a propósito y cualquiera puede ver y retomar el proceso de otra. No lo confundas
  con la regla de ownership, que aplica a candidatos y dice que la identidad sale del token.
- Consultas siempre parametrizadas. Sin PII en logs.

**Definición de terminado**
Un endpoint no está terminado sin tests de integración (xUnit + Testcontainers, Postgres real): caso
feliz, sin token → 401, rol equivocado → 403/404, payload inválido → 400. Y todos en verde.

---

## 3. Los tres cambios

Ninguno crea una entidad nueva ni un endpoint nuevo. **Si te encontrás creando
`DashboardQueueController`, parate: el diseño es extender lo que existe.**

### C-1 · `/application` filtra por reclutadora y por si ya se envió

Es el cambio que habilita las dos listas de la cola. `fn_crud_application`, opción `R`
(`db/migration/R__fn_crud_candidate.sql`, alrededor de la línea 318) gana dos parámetros:

| Parámetro | Tipo | Significado |
|---|---|---|
| `p_recruiter_id` | `integer DEFAULT NULL` | NULL = todas. Filtra por `vacancy.recruiter_id` |
| `p_submitted` | `boolean DEFAULT NULL` | NULL = ambas · `true` = `submitted_at IS NOT NULL` · `false` = `IS NULL` |

**Orden**: `submitted_at ASC NULLS LAST`, y en empate `created_at ASC`. Lo que lleva más esperando
va primero — es una cola, no un listado.

Y devuelve **`total_count`** como los demás, con `count(*) OVER ()`.

Con eso, las dos secciones de la pantalla salen de la misma llamada:
- *Esperan tu evaluación*: `recruiterId=N&submitted=true&statusCode=INTERVIEWING`
- *Se están tardando*: `recruiterId=N&submitted=false`

**Por qué no un endpoint nuevo por sección**: son postulaciones filtradas de dos maneras. Una
entidad, un repo, un controller. Dos endpoints que devuelven `ApplicationDto` serían la misma
consulta con distinto nombre.

En `ApplicationController.List`, dos parámetros más de query. En `ApplicationDto`, dos campos:

```csharp
public long TotalCount   { get; init; }   // el listado deja de truncar en silencio
public bool VacancyOpen  { get; init; }   // ver C-3
```

**Criterio de aceptación**
- Un test que siembre dos vacantes con reclutadoras distintas y afirme que `recruiterId` devuelve
  sólo las de una. **Aserción contra las tablas, no contra la misma función.**
- Un test por cada valor de `submitted` (true, false, omitido).
- Un test que afirme el orden: la que lleva más tiempo esperando, primera.
- Un test que afirme que `total_count` es el total real y no el tamaño de la página: sembrá 25 y
  pedí `pageSize=10`.

### C-2 · `/dashboard` y `/dashboard/flagged` filtran por reclutadora

`recruiterId` opcional en los tres endpoints del `DashboardController`. Cuando viene, todos los
conteos, el embudo y la lista de señales se acotan a las vacantes de esa persona.

**Criterio de aceptación**: un test que siembre datos de dos reclutadoras y afirme que los seis
indicadores y el embudo cambian al filtrar. Sembrá con rangos acotados y **nunca asertes sobre un
conteo global**: la base de tests es compartida entre clases y esa aserción se rompe en cuanto otro
test agrega una fila. Ha fallado cuatro veces en este proyecto.

### C-3 · `ApplicationDto` dice si la vacante está abierta

Hoy la ficha de candidato ofrece "Evaluar" en procesos cerrados porque el DTO no trae ese dato, y la
API lo rechaza con un mensaje genérico. Es un `JOIN` que ya está en la consulta.

**Criterio de aceptación**: un test que cierre una vacante y afirme que sus postulaciones vuelven
con `vacancyOpen = false`.

---

## 4. Lo que NO hay que hacer

- **No crear una entidad `dashboard`** con su repo y su carpeta de DTOs. El tablero es una vista de
  postulaciones y vacantes; su controller ya existe.
- **No escribir SQL en el repositorio.** Si te falta un dato, se agrega a la función.
- **No inventar códigos de error.** Esto son lecturas: no deberían fallar con nada nuevo.
- **No tocar `fn_evaluation_editable` ni las guardas de `vacancy.open`.** Se acaban de escribir con
  sus tests.
- **No agregar `pageSize` mayor "para que quepa todo".** El arreglo es paginar y devolver el total.
- **No mencionar a ninguna IA** en commits, PR ni issues. Rubén es el único autor.

---

## 5. Cómo verificar y reportar

El pipeline corre más que los tests. Antes de dar esto por terminado:

```bash
dotnet build
dotnet test
```

Y pegá la **salida literal** de los dos, más `git status --short` y el enlace a la ejecución de
GitHub Actions en verde. **Un informe en prosa no cuenta**: en las dos rondas anteriores del
frontend, un "todo verde" convivió con el árbol sin compilar y con el despliegue caído.

Por cada test nuevo: **rompé a propósito el código que cubre y confirmá que el test falla.** Decime
qué rompiste y qué falló. Un test que pasa con y sin el arreglo no cubre nada.

Y aplicá acá la lección que costó dos despliegues en el frontend: **correr los tests en tu máquina
no es el pipeline.** Mirá que la ejecución de GitHub quede en verde antes de decir que terminaste.
