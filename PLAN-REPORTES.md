# Plan — Reportería

**Estado: PLAN, NO EJECUTADO.** Escrito el 2026-08-14.

Tres reportes, exportables a PDF y CSV, sobre datos que ya están en la base. **No se agrega ni una
tabla.**

---

## 1. Cómo trabajar

Una tarea a la vez, en orden, cada una con su commit. Antes de cada una, abrí los archivos citados y
confirmá que el problema es el que dice el plan.

**La pantalla se construye con la skill `impeccable`.** Es superficie nueva, así que se empieza por
`/impeccable shape` —que produce el brief y espera confirmación— y sólo después se implementa.
`PRODUCT.md` y `DESIGN.md` son entrada obligatoria de esa skill. No la saltes: una pantalla de
reportes es exactamente donde es fácil caer en la rejilla de tarjetas con métrica gigante que
`PRODUCT.md` rechaza por nombre.

Antes de dar cualquier tarea por terminada:

```bash
dotnet build && dotnet test                       # API
npx tsc --noEmit; echo "tsc exit=$?"              # Frontend
npx vitest run
npm run build                                     # corre ESLint sobre los tests
```

Informe como salida literal de esos comandos, más `git status --short` y el enlace a GitHub Actions
en verde. Cada test nuevo se rompe a propósito y se confirma que falla.

---

## 2. Decisiones ya tomadas — no las reabras

### Vistas sí. Materializadas no.

Pediste vistas y son la herramienta correcta **para legibilidad y reuso**: los tres reportes
comparten la misma espina —postulación → vacante → cliente/reclutadora— y repetirla en tres
funciones es donde empiezan a divergir.

**Vistas normales**, que son consultas con nombre y no almacenan nada.

**Materializadas, no.** Guardan el resultado, o sea datos derivados, que es justo lo que el
`CLAUDE.md` prohíbe: *"los conteos se calculan, no se almacenan"*. Y traen una pregunta que hoy no
hace falta contestar: cuándo se refrescan y qué se muestra mientras tanto.

Con los volúmenes de este negocio —tres reclutadoras, un puñado de empresas, cientos de
postulaciones— una consulta agregada con los índices correctos responde en milisegundos. Optimizar
antes de tener el problema cuesta correctitud y no gana nada.

> **Cuándo revisarlo**: si un reporte pasa de **1 segundo** con datos reales, o si `application`
> supera las **100.000 filas**. Ahí sí, y con `EXPLAIN ANALYZE` en la mano, no por intuición.

### El PDF reusa el mecanismo que ya existe

**No agregues una librería de PDF.** `lib/pdf/print.ts` ya imprime una ruta de la aplicación con
Chromium headless, y resuelve lo difícil: la autenticación por `addInitScript` sin pasar el token
por la URL, el `data-sheet-ready` que espera a que la página termine, y `@page A4 landscape`.

Los reportes se imprimen igual: una ruta bajo `app/hoja/`, y `app/descargar/` la convierte en PDF.

> Nota de documentación: `ARQUITECTURA.md §1` dice que el PDF se hace con QuestPDF. **El código no
> usa QuestPDF**, usa Playwright. El documento está desactualizado; corregilo en el mismo commit.

### El CSV se genera en el servidor

En el cliente sólo se puede exportar lo que está en pantalla, o sea la página actual. El CSV se
pide al servidor, con la misma autenticación y los mismos filtros que el reporte.

Tres cosas que un CSV en español necesita y casi siempre se olvidan:

- **BOM UTF-8** al inicio (`﻿`). Sin él, Excel en Windows abre `Corporación` como `CorporaciÃ³n`.
- **Separador**: Excel en configuración regional española espera `;`, no `,`. Emitir `sep=;` en la
  primera línea lo resuelve sin romper a quien use coma.
- **Fechas como texto ISO** (`2026-08-14`), no como número de serie.

### El mes se agrupa en hora de Guatemala

Todas las marcas de tiempo son `timestamptz`, o sea que se guardan en UTC. Agrupar por mes sin
convertir mete las postulaciones creadas después de las 18:00 del último día del mes **en el mes
siguiente**. Guatemala es UTC−6 sin horario de verano.

```sql
date_trunc('month', a.created_at AT TIME ZONE 'America/Guatemala')
```

Esto aplica a los tres reportes y al histórico mensual del cliente que ya existe —**revisá si ese
también tiene el defecto** y arreglalo si es así.

---

## 3. Los índices que faltan

Los de clave foránea ya están (`vacancy.client_id`, `vacancy.recruiter_id`,
`application.vacancy_id`, `application.status_id`). Lo que falta es lo que la reportería agrupa y
filtra. Migración versionada nueva, `V009__reporting_indexes.sql`:

| Índice | Para qué |
|---|---|
| `application (created_at)` | Agrupar por mes y acotar por rango de fechas |
| `application (vacancy_id, created_at)` | El patrón más común: postulaciones de las vacantes de un cliente en un rango. Evita leer todas las del cliente para después filtrar |
| `application (submitted_at) WHERE submitted_at IS NOT NULL` | Tiempo hasta enviar. Parcial porque las no enviadas no participan del cálculo |
| `vacancy (created_at)` | Vacantes abiertas por mes |

**Antes de crearlos, medí.** Corré `EXPLAIN ANALYZE` de cada consulta del reporte sin los índices y
con ellos, y **pegá las dos salidas en el informe**. Un índice que no cambia el plan es peso muerto
en cada escritura. Si alguno no aporta, no lo agregues y decilo.

**Comprobá antes si la fecha de decisión existe** como columna. Si el reporte de resultados la
necesita y no está, decilo en vez de inventarla.

---

## 4. Los tres reportes

Todos bajo `ReportController`, policy `Staff`, con filtro de rango de fechas y paginación.

**Una vista compartida** en `R__vw_reporting.sql` con la espina común —postulación con su vacante,
cliente, reclutadora, estado y las fechas ya convertidas a hora de Guatemala— y las tres funciones
consultándola. Es lo que evita que los tres reportes cuenten distinto la misma cosa.

### R-1 · Por empresa cliente

Cuántos procesos, cuántos candidatos y cómo terminaron, por empresa y por mes.

Columnas: empresa · mes · vacantes abiertas · candidatos inscritos · formularios enviados ·
evaluados · contratados · tiempo medio hasta enviar.

Es el que más valor tiene: es lo que se le enseña al cliente para renovar.

### R-2 · Por reclutadora

Mismas métricas agrupadas por quien lleva el proceso.

⚠️ **Una advertencia de producto, no técnica.** Son tres personas sobre una base compartida donde
*"cualquiera puede retomar el proceso de otra"* — eso es un principio del producto, no un accidente.
Un reporte que las compara entre sí, con números chicos, invita a leer como rendimiento lo que
puede ser reparto de trabajo o suerte en la dificultad de las vacantes.

Constrúyelo, pero **preséntalo como carga de trabajo, no como ranking**: sin ordenar por
"productividad", sin destacar a nadie, y sin colores de semáforo. Si te parece que el diseño empuja
hacia la comparación, decilo en el brief de `impeccable`.

### R-3 · Resultados del proceso

El embudo: de los candidatos inscritos, cuántos enviaron, cuántos se evaluaron, cuántos se
presentaron al cliente y cuántos se contrataron. Con los tiempos entre etapas.

Es el que dice si el método funciona.

**Criterio de aceptación de los tres.** Un test por reporte que siembre datos en dos meses y dos
empresas, y afirme los números por celda —**contra las tablas, no contra la propia función**—. Uno
que afirme que un mes sin actividad sale en cero y no se salta. Y uno de zona horaria: una
postulación creada a las **23:00 del último día del mes en hora de Guatemala** debe caer en ese mes
y no en el siguiente. Ese último es el que atrapa el error más caro y el más difícil de ver.

**Nunca asertes sobre conteos globales**: la base de tests es compartida entre clases y eso se rompe
según el orden de ejecución. Acotá por lo que sembró el test.

---

## 5. Exportación

### CSV

`GET /api/report/{tipo}/csv` con los mismos filtros. Devuelve `text/csv; charset=utf-8`, con
`Content-Disposition: attachment` y un nombre que diga qué es y de cuándo:
`Reporte por empresa 2026-01 a 2026-08.csv`.

Se genera desde la misma función que el reporte en pantalla. **Si el CSV y la tabla salen de
consultas distintas, algún día van a discrepar.**

**Criterio de aceptación**: un test que pida el CSV y afirme que la primera fila de datos coincide
con la primera de la respuesta JSON del mismo filtro. Y uno que afirme que el BOM está.

### PDF

Ruta imprimible bajo `app/hoja/reporte/[tipo]`, y `app/descargar/reporte/[tipo]` que la imprime con
`printSheet`. Mismo patrón que la hoja del cliente.

El PDF de un reporte es **vertical**, no apaisado: es una tabla larga, no una gráfica ancha. Y lleva
en la cabecera el rango de fechas y los filtros aplicados — un reporte impreso sin decir de qué
periodo es, no sirve para nada.

**Criterio de aceptación**: generar el PDF de un reporte con 40 filas y afirmar que **la cabecera de
la tabla se repite en cada página** (`thead { display: table-header-group }`) y que ninguna fila
queda partida entre páginas. Verificalo sobre el PDF generado, no sobre el CSS.

---

## 6. La pantalla

`/reportes` en la barra lateral. Policy: la misma que decida el usuario para el catálogo —
**preguntá si no está claro**.

**Se construye con `impeccable`, empezando por `/impeccable shape`.** Puntos de partida para ese
brief:

- Un reporte se lee para **contestar una pregunta y exportarlo**. La exportación no es un adorno al
  pie: es la mitad del propósito.
- El rango de fechas va en la URL. Un reporte que no se puede compartir con un enlace obliga a
  explicar por chat cómo llegar a él.
- Los números en columna llevan `font-variant-numeric: tabular-nums`, que ya está en `globals.css`.
- **Nada de rejilla de tarjetas con métrica gigante.** Es la anti-referencia que `PRODUCT.md` rechaza
  por nombre y el tablero acaba de salir de ella.
- Cada sección con sus tres estados, usando `QueryState`. Un reporte vacío por un rango sin datos
  dice *"no hubo actividad en este periodo"*, no se queda en blanco.

---

## 7. Lo que NO hay que hacer

- **No crear tablas de resumen ni vistas materializadas.**
- **No agregar una librería de PDF.** Se reusa `printSheet`.
- **No generar el CSV en el navegador.**
- **No agrupar por mes sin convertir la zona horaria.**
- **No crear índices sin medir** con `EXPLAIN ANALYZE` antes y después.
- **No inventar códigos de error.** Son lecturas.
- **No mencionar a ninguna IA** en commits, PR ni issues.
