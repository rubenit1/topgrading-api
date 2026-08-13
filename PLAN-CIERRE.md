# Plan de cierre — los cuatro huecos de servidor y el tablero

**Estado: PLAN, NO EJECUTADO.** Escrito el 2026-08-13. Es el último trabajo pendiente del proyecto.

Toca los dos repos. **Empezá por la API**: la pantalla del tablero depende de datos que ya existen,
pero A-1 cambia un DTO que el frontend consume.

---

## Cómo trabajar

**Una tarea a la vez, en el orden de abajo.** No arranques la siguiente hasta que la anterior tenga
su criterio de aceptación cumplido y su commit hecho. Un commit por tarea, con su mensaje
explicando *por qué*, no *qué*.

**Antes de escribir código en cada tarea**: abrí los archivos citados y confirmá que el problema es
el que dice el plan. Si no lo es, decilo y parate — el plan puede estar equivocado.

**Antes de dar una tarea por terminada**, en este orden:

```bash
# API
dotnet build && dotnet test

# Frontend
npx tsc --noEmit; echo "tsc exit=$?"
npx vitest run
npm run build          # ← el que tumbó dos despliegues; corre ESLint sobre los tests
```

**Y después del push, mirá que GitHub Actions quede en verde.** Correr los tests en tu máquina no
es el pipeline. Dos despliegues cayeron por esto: uno por un test de navegador sin tiempo propio,
otro por reglas de ESLint que sólo se ven en `npm run build`.

**Cada test nuevo se rompe a propósito** y se confirma que falla. Si pasa con y sin el arreglo, no
cubre nada y no cuenta.

**Dos tareas de este plan son decisiones que no son tuyas** (A-3 y A-4). Están marcadas. Preguntá y
esperá respuesta; no elijas por tu cuenta.

---

## A · Los cuatro huecos de servidor (`topgrading-api`)

### A-1 · Las preguntas de cultura no avisan que están congeladas

**El problema.** `fn_vacancy_set_culture_questions` (`db/migration/R__fn_crud_vacancy.sql`, ~línea
385) rechaza con `42201` cuando ya existe una respuesta en `application_culture_answer`. Pero
`fn_vacancy_culture_question_list` (~línea 374) devuelve sólo `(id, question_text, sort_order)`, así
que **el frontend no puede saberlo hasta que intenta guardar**. La reclutadora escribe tres
preguntas, guarda, y ahí se entera de que perdió el trabajo.

**Qué hacer.** `fn_vacancy_culture_question_list` devuelve además `frozen boolean`: si existe alguna
fila en `application_culture_answer` para esa vacante. **Derivado, calculado en la consulta, nunca
almacenado** — la 3FN es regla no negociable en este proyecto. Exponerlo en `CultureQuestionDto`
como `Frozen`.

**Ojo**: la bandera es de la vacante, no de cada pregunta. Si te resulta raro repetir el mismo valor
en cada fila, tenés razón — pero cambiar la forma de la respuesta rompe al consumidor. Repetilo.

**Criterio de aceptación.** Un test que siembre una respuesta de cultura a mano (SQL directo, que en
tests está permitido y es lo preferido) y afirme que la lista vuelve con `frozen = true`; otro sin
respuestas que afirme `false`. **Aserción contra la tabla, no contra la misma función.**

**Después, en el frontend**: `components/vacancy/EvaluationScope.tsx` ya tiene el estado `frozen` y
hoy sólo se entera al recibir el rechazo. Cablealo a la lectura y quitá el botón de editar de
entrada. El comentario del componente explica por qué estaba así; actualizalo.

---

### A-2 · El DPI sólo se valida en el cliente

**El problema.** `lib/validation/nationalId.ts` (en `topgrading-web`) implementa el dígito
verificador y la tabla de municipios por departamento. El servidor sólo exige `^\d{13}$`:
`Topgrading.Api/DTOs/Candidate/CandidateDtos.cs:27` y `fn_candidate_enrol`, que sólo comprueba
no-vacío. `ARQUITECTURA §10.0.1` clasifica esto como **regla estructural del propio dato**, que se
valida en ambos lados: en el DTO para que la corrección llegue sin viaje al servidor, y en SQL
porque es la última línea y el DTO puede cambiar.

**Por qué importa**: el DPI es lo que reconoce a alguien que ya pasó por otro proceso. Un dígito mal
tecleado que el servidor acepta crea una segunda persona, y el historial anterior desaparece de la
vista de la reclutadora.

**El algoritmo**, exactamente como está en el frontend y en el validador del Ministerio de Finanzas:

- 13 dígitos: 8 de correlativo, 1 verificador, 2 de departamento, 2 de municipio.
- Verificador: suma de cada uno de los 8 primeros por su peso (2 a 9), módulo 11. Si el resto es 10
  no existe dígito que lo iguale, así que ese correlativo se rechaza solo.
- Departamento entre 1 y 22. Municipio entre 1 y el tope de ese departamento:
  `[17, 8, 16, 16, 13, 14, 19, 8, 24, 21, 9, 30, 32, 21, 8, 17, 14, 5, 11, 11, 7, 17]`

**No inventes un código de error nuevo**: usá `40001` (payload inválido), que es lo que ya devuelve
esa función para campos mal formados, y documentalo en la cabecera del `.sql`.

**Criterio de aceptación.** Tests contra la función con: un DPI válido (`1609010060101`, verificador
calculado a mano: 1·2+6·3+9·5+1·7 = 72, y 72 mod 11 = 6); el mismo con el verificador movido en uno
(`1609010070101`) → rechazo; departamento 00 y 23 → rechazo; municipio 06 en el departamento 18, que
sólo tiene 5 → rechazo. **Los verificadores se calculan a mano en el test, no con la función que se
prueba**: verificar con la misma función es circular.

---

### A-3 · El límite de reenvío existe en la documentación y no en el código ⚠️ PREGUNTAR

`CLAUDE.md` dice: *"Reenvío de credenciales: sólo a rol Candidate, **con límite**"*. En la base no
hay ninguna guarda; `V001__schema.sql:57` dice que el conteo se deriva y nunca se almacena. Y
`fn_auth_resend_candidate_credentials` sólo devuelve `40401` y `40302`.

**No lo implementes ni lo borres por tu cuenta.** Son dos caminos distintos:

- Implementarlo: hace falta decidir el límite y la ventana, y **registrar un código nuevo** en
  `ErrorCode.cs`, en la tabla del §10 de `ARQUITECTURA.md` y en la cabecera del `.sql`.
- Quitarlo del documento: la regla deja de existir y el frontend borra el mensaje que hoy la nombra.

**Preguntá cuál de los dos y esperá.**

---

### A-4 · El reenvío no comprueba si el proceso está cerrado ⚠️ PREGUNTAR

De las cuatro operaciones que la interfaz declara apagadas al cerrar un proceso, tres ya las hace
cumplir el servidor. Ésta no: `POST /candidate/{id}/resend-credentials` opera sobre la persona, no
sobre la postulación, así que **no tiene noción de vacante**. Hoy la interfaz sólo esconde el botón,
y esconder es cortesía, no protección.

Dos salidas, y ninguna es obvia:

- Cambiar el contrato del endpoint para que reciba la postulación y pueda mirar `vacancy.open`.
- Dejarlo como está y **suavizar el texto** de la interfaz, que hoy promete más de lo que cumple.

**Preguntá y esperá.**

---

## B · La pantalla del tablero (`topgrading-web`, Fase 7)

**No la empieces hasta cerrar A-1**, que cambia un DTO.

**El problema.** `app/(app)/page.tsx` con `app/(app)/page.module.css` es la pantalla más visitada y
la única que se ve hecha con plantilla: `.cardValue` (`1.75rem/700`) sobre `.cardLabel`
(`0.8125rem` en `--text-muted`) es la métrica gigante con etiqueta chica que `PRODUCT.md` rechaza
por nombre, y `.stage` justo debajo es **una segunda fila del mismo objeto**. Dos rejillas
consecutivas de tarjetas idénticas. Puntúa 19/40.

Y las ocho tarjetas no dicen nada accionable: "12 esperando" no informa si son de esta semana o del
trimestre pasado, ni cuáles son de quien mira, en una base que comparten tres personas.

**Qué construir.** Una cola de trabajo que responde *"¿qué me toca hoy?"*:

```
Buenos días, Marta
4 esperan evaluación · 12 sin enviar · 7 vacantes abiertas       [ver todo el equipo]

ESPERAN TU EVALUACIÓN                        4
  Ana Lucía Morales   Gerente de Op.   envió hace 2 días   →

SE ESTÁN TARDANDO                            3
  Luis Morales        Jefe de Planta   invitado hace 9 días

CONVIENE REVISAR EN LA ENTREVISTA           20 de 47
  Ana Lucía Morales   brecha de 1a 3m · salario a la baja
```

**Los datos ya existen** (commit `caf6134`):

| Sección | Llamada |
|---|---|
| Esperan tu evaluación | `/application?recruiterId=N&submitted=true&statusCode=INTERVIEWING` |
| Se están tardando | `/application?recruiterId=N&submitted=false` — filtrá en cliente por `createdAt` de más de **7 días** |
| Conviene revisar | `/dashboard/flagged?recruiterId=N` — ya trae `totalCount`, **paginá de verdad** |
| La línea de contexto | `/dashboard?recruiterId=N` |

El listado de postulaciones viene ordenado por `submitted_at ASC NULLS LAST`: lo que lleva más
esperando va primero. **No lo reordenes en el cliente.**

**Reglas para esta pantalla:**

- **Fuera `.cardValue` y `.stageCount`.** Los números pasan a una línea de contexto en prosa.
- Usá `PageHeader`, `TableShell`, `ErrorNote`, `EmptyState`, `StatusTag` y `QueryState`. El tablero
  tiene siete primitivas disponibles y **no usa ninguna**: reimplementa tabla, error y vacío en CSS
  local. Cada copia es un lugar donde el sistema puede divergir sin que nada avise.
- El cambio "mis procesos / todo el equipo" va en la URL, no sólo en `useState`: en una herramienta
  que tres personas comparten, "mirá esto" debería ser un enlace que se pega.
- Cada sección con sus tres estados. Un vacío en "esperan tu evaluación" es una **buena noticia** y
  el texto debe decirlo así, no anunciar una ausencia.
- Las señales no llevan rojo ni ícono de alerta: son preguntas para la entrevista, no acusaciones.

**Criterio de aceptación.**
- `grep -c "cardValue\|stageCount" app/\(app\)/page.module.css` devuelve `0`.
- Un test que fuerce el fallo de cada consulta y afirme que aparece el error con reintento.
- Un test que afirme que la lista respeta el orden que envía el servidor.
- La paginación de señales funciona y muestra "20 de 47", no 20 a secas.

---

## Lo que NO hay que hacer

- **No crear entidades ni endpoints nuevos.** El tablero es una vista de postulaciones y vacantes.
- **No escribir SQL crudo** en `Repositories/`, `Services/` ni `Controllers/`.
- **No inventar códigos de error.** A-2 usa `40001`. A-3 necesita uno nuevo *sólo si* la respuesta a
  la pregunta es implementarlo, y entonces se registra en los tres sitios.
- **No usar `42201`** para nada nuevo: es un cajón de más de diez reglas y de él no se puede derivar
  una causa.
- **No asertar sobre conteos globales** en los tests: la base es compartida entre clases y eso se
  rompe según el orden de ejecución. Ha fallado cuatro veces en este proyecto.
- **No mencionar a ninguna IA** en commits, PR ni issues.
