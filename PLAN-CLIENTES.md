# Plan — el catálogo de empresas cliente

**Estado: PLAN, NO EJECUTADO.** Escrito el 2026-08-13.

---

## 1. Qué existe ya, y por qué importa

**No estás creando una entidad. La estás completando.** Antes de escribir nada, mirá esto:

| Ya existe | Dónde |
|---|---|
| Tabla `client` con `id`, `name`, `active`, `created_at/by`, `updated_at/by` | `db/migration/V001__schema.sql:203` |
| `fn_crud_client` con las seis operaciones: `C` crear · `R` listar paginado · `I` por id · `U` actualizar · `D` dar de baja · `A` reactivar | `db/migration/R__fn_crud_client.sql` |
| `ClientController` completo, con `D` y `A` restringidos a `AdminOnly` | `Topgrading.Api/Controllers/ClientController.cs` |
| Auditoría: `CLIENT_CREATED`, `CLIENT_UPDATED`, `CLIENT_DEACTIVATED`, `CLIENT_REACTIVATED` | `Topgrading.Api/Helpers/AuditAction.cs:30-33` |
| Guarda de negocio: no se puede dar de baja un cliente con vacantes abiertas | `R__fn_crud_client.sql` |

**Lo que falta es sólo esto:**

1. Los datos de contacto y el NIT como columnas del cliente.
2. El histórico mensual de candidatos.
3. Una pantalla de catálogo donde administrarlos sin tocar código.

Si te encontrás escribiendo un `ClientRepo` nuevo o una función `fn_crud_company`, parate: ya están.

---

## 2. Reglas del repo que aplican acá

De `../Topgrading/CLAUDE.md` y `ARQUITECTURA.md`.

- **Todo el código en inglés**: columnas, funciones, DTOs, propiedades. Los textos que ve la
  reclutadora, en español.
- BD en `snake_case`, tabla en singular, `timestamptz` siempre.
- **Cero SQL crudo** en `Repositories/`, `Services/` y `Controllers/`. Todo pasa por la función.
- **Borrado lógico** con `active boolean`. Nunca `DELETE` de datos de negocio.
- Migraciones: **el DDL es versionado** (`V007__*.sql`) y **una migración aplicada nunca se edita**;
  las funciones son repetibles (`R__*.sql`) y se editan en su sitio. Todo en transacción, con
  `-- ROLLBACK;` comentado al final.
- Cada `R__fn_*.sql` documenta en su cabecera los códigos que devuelve. **No inventes códigos**: la
  fuente de verdad es `Helpers/ErrorCode.cs`.
- Todo listado pagina y devuelve total.

---

## 3. Los tres cambios

### C-1 · Datos de contacto y NIT

**Migración versionada nueva**, `db/migration/V007__client_contact_details.sql`. Todas las columnas
**nullable**: hay clientes ya creados y el alta rápida desde la vacante debe seguir funcionando.

| Columna | Tipo | Por qué |
|---|---|---|
| `contact_name` | `varchar(200) NULL` | Mismo límite que `name` |
| `contact_phone_1` | `varchar(20) NULL` | **Texto, no número.** Un teléfono lleva `+502`, ceros a la izquierda y a veces extensión; guardarlo como entero los pierde |
| `contact_phone_2` | `varchar(20) NULL` | El segundo número |
| `email` | `varchar(254) NULL` | 254 por RFC 5321, que es el límite que el proyecto ya usa para correo |
| `nit` | `varchar(15) NULL` | NIT guatemalteco: hasta 8 dígitos, guion y dígito verificador (`12345678-9`), más margen |

**El NIT es único cuando existe.** Dos empresas no comparten NIT, y ese es justamente el dato que
evita crear la misma empresa dos veces — que es el problema que estamos resolviendo. Pero es
nullable, así que va índice único parcial:

```sql
CREATE UNIQUE INDEX ux_client_nit ON client (nit) WHERE nit IS NOT NULL;
```

Un NIT repetido devuelve **`40901`** (duplicado), que ya existe. No inventes uno nuevo.

Después: `fn_crud_client` acepta y devuelve los cinco campos en `C`, `R`, `I` y `U`. Y los DTOs
—`ClientDto`, `ClientCreateDto`, `ClientUpdateDto`— con validación por Data Annotations **en el
DTO, nunca en el controller**: `[EmailAddress]`, `[MaxLength]` y un `[RegularExpression]` para el
NIT.

**Ojo con `U`.** La actualización no debe borrar lo que no viene. Decidí explícitamente si el `PUT`
reemplaza el registro entero (y entonces el formulario manda todos los campos) o si sólo toca lo
que llega. **Reemplazo completo es lo correcto acá** y es lo que ya hace el resto del proyecto:
más simple de razonar y el formulario siempre trae todo.

**Criterio de aceptación.** Un test que cree un cliente con los cinco campos y los lea de vuelta.
Otro que actualice sólo el teléfono y afirme que **el NIT y el correo siguen ahí**. Otro que
intente dos clientes con el mismo NIT y afirme `40901`. Y uno que cree un cliente **sin** ninguno
de los campos nuevos, para probar que el alta rápida desde la vacante no se rompió. Aserciones
contra las tablas, no contra la misma función.

---

### C-2 · El histórico mensual — se calcula, no se almacena

⚠️ **Éste es el punto donde es fácil equivocarse.** La forma intuitiva es una tabla
`client_monthly_stats` que se va llenando. **No lo hagas.** El `CLAUDE.md` es explícito:

> **3FN**: nada de datos derivados ni columnas duplicadas entre tablas (los conteos se calculan, no
> se almacenan).

Cuántos candidatos tuvo una empresa en un mes **ya está en la base**: son las postulaciones de las
vacantes de ese cliente, agrupadas por mes. Una tabla de resumen sería un segundo lugar donde vive
el mismo dato, y el día que discrepen nadie va a saber cuál creer.

**Función nueva** en `R__fn_crud_client.sql`:

```
fn_client_monthly_history(p_client_id integer, p_months integer DEFAULT 12)
RETURNS TABLE (month date, candidate_count bigint, vacancy_count bigint, hired_count bigint)
```

- `month`: el primer día del mes, `date_trunc('month', ...)`. El proyecto ya alinea fechas al
  primer día del mes para los cálculos de brechas; misma convención.
- `candidate_count`: postulaciones creadas ese mes en vacantes de ese cliente.
- `vacancy_count`: vacantes abiertas ese mes para ese cliente.
- `hired_count`: postulaciones que terminaron en `ACCEPTED` ese mes.

**Devolvé también los meses en cero.** Un histórico con huecos no se puede graficar ni comparar;
generá la serie con `generate_series` y hacé `LEFT JOIN` contra los conteos. Un mes sin actividad
es información, no ausencia de información.

Endpoint: `GET /api/client/{id}/monthly?months=12`, policy `Staff`.

**Criterio de aceptación.** Un test que siembre postulaciones en dos meses distintos y afirme los
conteos por mes; otro que afirme que **un mes sin actividad aparece con cero** y no se salta. No
asertes sobre totales globales: la base de tests es compartida y eso se rompe según el orden de
ejecución — acotá por el cliente que sembraste.

---

### C-3 · La pantalla del catálogo (`topgrading-web`)

Hoy las empresas se crean sueltas desde el formulario de vacante, y no hay dónde editarlas.

**Dónde va.** Junto a las competencias, en `/catalogos`, que es la sección de administración y hoy
sólo tiene un catálogo. Conviene que tenga dos secciones o dos pestañas.

⚠️ **Esto es una decisión, no un detalle técnico. Preguntá antes de implementarla.**
`/catalogos` está protegido con `AdminOnly`, pero hoy **una reclutadora puede crear un cliente**
desde el formulario de vacante (`ClientController` es `Staff`, sólo la baja y la reactivación son
`AdminOnly`). Hay que decidir:

- **(a)** El catálogo completo es `AdminOnly` y el alta rápida desde la vacante sigue existiendo
  para `Staff`. La reclutadora crea con el nombre y la propietaria completa los datos después.
- **(b)** Todo el catálogo pasa a `AdminOnly` y se quita el alta rápida: la reclutadora ya no puede
  crear empresas.

**(a) mantiene el flujo actual funcionando; (b) es más estricto. No elijas vos.**

**Qué construir**, una vez decidido: listado paginado con nombre, NIT, contacto y estado; alta y
edición con formulario **en página, nunca en modal** (`DESIGN.md` lo prohíbe por nombre); baja y
reactivación con `InlineConfirm`; y el histórico mensual en la ficha del cliente.

**Usá las primitivas que ya existen** — `PageHeader`, `TableShell`, `QueryState`, `Field`,
`ErrorNote` con `onRetry`, `EmptyState`, `RowActions`, `InlineConfirm`. Ninguna se escribe de nuevo.

Para el histórico: una tabla de meses es suficiente y honesta. Si hacés gráfica, la escala de la
marca es marino, y **el cian sólo como relleno, nunca como texto** — da 1.94:1 sobre blanco. El
arco verde→rojo está reservado a la escala de desempeño; no lo uses acá.

**Criterio de aceptación.** Crear, editar, dar de baja y reactivar desde la pantalla, sin tocar
código. Un cliente con vacantes abiertas **no se puede dar de baja** y el mensaje lo explica (esa
guarda ya existe en SQL). Un NIT repetido muestra un mensaje claro, no un error genérico. Y las
cuatro operaciones dejan su registro en `audit_event` — verificalo leyendo la tabla en un test, que
es lo único que prueba que la auditoría existe de verdad.

---

## 4. Lo que NO hay que hacer

- **No crear una entidad ni un repo nuevos.** `client` ya existe con sus seis operaciones.
- **No crear una tabla de resumen mensual.** Ver C-2.
- **No inventar códigos de error.** El NIT duplicado es `40901`.
- **No guardar teléfonos como números.**
- **No usar modales** para el alta ni la edición.
- **No asertar sobre conteos globales** en los tests.
- **No mencionar a ninguna IA** en commits, PR ni issues.

---

## 5. Verificación y reporte

```bash
# API
dotnet build && dotnet test

# Frontend
npx tsc --noEmit; echo "tsc exit=$?"
npx vitest run
npm run build          # corre ESLint sobre los tests; su ausencia tumbó dos despliegues
```

Pegá la **salida literal** de esos comandos, `git status --short`, y el enlace a la ejecución de
GitHub Actions en verde. Por cada test nuevo, **rompé a propósito** el código que cubre y decime
qué falló. Un test que pasa con y sin el arreglo no cubre nada.

Correr los tests en tu máquina no es el pipeline: mirá que GitHub quede en verde antes de decir que
terminaste.
