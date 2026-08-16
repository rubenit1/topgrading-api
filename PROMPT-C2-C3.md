# Encargos C-2 y C-3 — listos para lanzar

**No lanzar todavía.** Los dos dependen de listas que tiene que mandar Daphnee. Este archivo existe
para que el día que lleguen, el trabajo arranque sin volver a pensarlo.

| Encargo | Qué falta para poder lanzarlo |
|---|---|
| C-2 · Catálogo de puestos | La lista de puestos de Daphnee |
| C-3 · Catálogo de preguntas y su PDF | El catálogo de preguntas, la respuesta a la ambigüedad de abajo, y el nombre del documento nuevo |

---

## Antes de pegar cualquiera de los dos

Van con las reglas de siempre, que a estas alturas ya no hace falta repetir en el cuerpo del
encargo pero sí que estén a la vista:

- Una tarea a la vez con su commit. Cada prueba nueva se rompe a propósito y se confirma que falla.
- `dotnet build && dotnet test` en la API. `tsc` + `vitest` + **`npm run build`** en el frontend.
- **Las migraciones se prueban contra una base local ya migrada**, no sólo contra la de los tests:
  Testcontainers levanta una base nueva donde todo se crea por primera vez y no atrapa un
  `CREATE OR REPLACE` que cambia una firma. La última versión aplicada es **V017**.
- **Terminar incluye el push y las Actions en verde.** Ya pasó que quedaran commits sin empujar y
  producción siguiera con el código viejo mientras el trabajo estaba dado por terminado.
- "Verificado" significa un comando corrido y su salida pegada. Si algo no se pudo comprobar, se
  dice; un pendiente declarado vale más que un "verificado" que no aguanta.
- Sin emojis y sin mencionar IA en commits, PRs ni nada que llegue a GitHub.

---

## C-2 · Catálogo de puestos

Hoy `position_name` es texto libre `varchar(200)`. Por eso *"Gerente de Operaciones"* y *"Gerente de
operaciones"* son dos cosas distintas y los reportes no pueden agrupar por puesto, que es
exactamente lo que se pidió en la demo.

**Lo primero, y es la trampa de este encargo: `position` NO es `position_template`.** Ya existe una
tabla `position_template` y es otra cosa: el perfil de competencias (Administrativa, Jefatura,
Gerencial). El puesto es *"Gerente de Operaciones"*; el perfil es *"Gerencial"*. Confundirlas
arruina el modelo. Si al leer el código te parece que ya está resuelto, es esta confusión.

**Lo segundo, y no es negociable: sólo `vacancy` referencia el catálogo. `job` no.** La vacante es un
puesto que Assertive define y por eso se puede catalogar. `job.position_name` es el cargo que el
candidato tuvo en **otra empresa**, y esa empresa le puso el nombre que quiso. Obligar el historial
laboral de una persona a encajar en el catálogo de Assertive corrompe el dato que el informe entero
existe para mostrar. Se queda como texto libre.

Entidad nueva `position` con el patrón `fn_crud_position`, administrable desde Catálogos, y el
permiso que corresponda del motor de permisos. Nombres en singular, `active` para borrado lógico,
`smallint` identity como el resto de los catálogos.

**Migrar las vacantes existentes:** crear una fila de catálogo por cada `position_name` distinto que
ya exista, apuntar cada vacante a la suya, y recién entonces quitar la columna vieja. En ese orden y
en migraciones separadas. **Confirmá con el usuario antes de ejecutarlo**, porque los nombres
actuales pueden tener erratas que conviene corregir a mano en vez de sembrarlas en el catálogo.

**Criterio de aceptación.** Una vacante no se crea con un puesto que no está en el catálogo. Un
puesto en uso no se puede desactivar sin que la función lo rechace con su código. Y una prueba que
compruebe que el reporte agrupa por puesto, que es la razón de todo esto.

---

## C-3 · Catálogo de preguntas, y su documento aparte

Son dos cosas que en la demo se hablaron juntas y conviene separar.

### La ambigüedad que hay que resolver antes de escribir código

El sistema **ya tiene** un banco de preguntas por competencia: la tabla `competency_question`,
administrable desde Catálogos. Lo que se pidió en la demo fue un catálogo centralizado "para no
acabar con cinco versiones de la misma pregunta y poder cuantificarlas".

**¿Es ése, o uno nuevo e independiente de las competencias?** Son dos implementaciones distintas y no
se puede asumir. Si es el que ya existe, el trabajo es de interfaz y de reportes, no de modelo de
datos. Preguntá y esperá la respuesta.

### El documento aparte

Daphnee fue explícita: el informe principal queda como está y las preguntas con sus respuestas van en
**otro documento**, que sí quiere compartir con el cliente.

Se construye como el resto: una ruta imprimible bajo `app/hoja/` y su endpoint de descarga bajo
`app/descargar/`, reusando `printSheet`. **Fijate en `app/hoja/[id]` y en `app/descargar/[applicationId]`
antes de inventar nada**: el patrón ya está resuelto, incluida la inyección del token para que el
navegador sin sesión pueda renderizar.

**Tres cosas que este documento hereda y que hay que respetar:**

1. **El informe principal se llama `ASSERTIVE 360 TALENT PROFILE`.** Este documento necesita su
   propio nombre formal y **no lo inventa quien implementa**: lo define Assertive. Hasta que lo
   manden, dejalo como una constante en un solo lugar, no repetido en la cabecera, el nombre del
   archivo y el título de la página.
2. **El documento de identificación del candidato no va.** El informe que se entrega al cliente lo
   excluye a propósito, y hay una prueba que lo sostiene. Este documento también se entrega al
   cliente: misma regla, y su propia prueba.
3. **Si lleva la foto, se pide con el token firmado**, no con la cabecera `Authorization`. Una
   etiqueta `<img>` no puede mandar cabeceras y el motor de impresión tampoco tiene sesión. Ya pasó
   una vez: la foto devolvía 401 y el `onError` la escondía, así que se veía igual que "no hay foto".

**Criterio de aceptación.** El documento se genera para una postulación enviada y falla con su código
propio si no lo está. No contiene el DPI. Y **se descarga de verdad en producción**, no sólo en una
prueba: abrí el PDF y miralo.
