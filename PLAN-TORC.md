# Plan — TORC: la referencia declarada contra la verificada

**Estado: PLAN, NO EJECUTADO.** Escrito el 2026-08-14.

---

## 1. Qué existe ya

**La mitad del TORC ya está construida**, y es la mitad difícil. Antes de escribir nada:

| Ya existe | Dónde |
|---|---|
| El candidato declara **obligatoriamente** cómo lo calificaría su jefe (`supervisor_rating_code`, `NOT NULL`) | `V001__schema.sql:310` |
| Nombre y puesto del jefe, obligatorios, con al menos un canal de contacto | `V001__schema.sql:311-315` |
| El consentimiento explícito para contactar a esos terceros | `V001__schema.sql:273` |
| La pantalla del candidato le advierte que **esas personas van a ser contactadas** | `components/form/JobStep.tsx` |
| Hallazgos de la reclutadora por empleo, incluido el **motivo real de salida** que puede diferir del declarado | tabla `job_interview` |
| El catálogo `supervisor_rating` con la escala 5–1 e «I» | `V001__schema.sql:176` |

**Lo que falta es un solo lado: la llamada.** Qué dijo el jefe cuando la reclutadora habló con él.

---

## 2. Una advertencia de producto, antes de diseñar nada

Pediste un **«Índice de Consistencia / Honestidad»** en el entregable del cliente. La primera mitad
es buena idea. **La segunda choca de frente con el producto**, y conviene decidirlo con los ojos
abiertos.

`PRODUCT.md`, principio 1:

> **La evidencia manda, no el juicio.** La plataforma **no emite veredictos**: calcula un promedio y
> marca inconsistencias, pero no etiqueta a nadie A/B/C — eso lo decide la reclutadora.

Y el principio 2: *"Una señal no es una acusación."*

Un número llamado **«índice de honestidad»**, calculado por software, impreso en un documento que
sale por correo a un tercero, sobre una persona nombrada, es exactamente un veredicto de carácter.
Y descansa en una sola llamada telefónica a una sola persona que puede recordar mal, tener un
conflicto con el candidato, o estar cubriéndose a sí misma por haberlo dejado ir.

Hay además un ángulo legal que conviene mirar: un documento que sale de la empresa calificando de
poco honesta a una persona identificada, con base en una llamada no grabada, es material de
reclamo. El proyecto ya cuida el nombre de la metodología por razones legales; esto pesa más.

**La propuesta**: conservá todo el valor y quitá el veredicto. Lo que el cliente necesita saber no
es "este señor miente", es **qué se verificó y qué encontramos**:

| En vez de | Mostrar |
|---|---|
| «Índice de honestidad: 62%» | «3 de 4 referencias contactadas coinciden con lo declarado» |
| «Candidato inconsistente» | «Logística Central — declaró 5, la referencia calificó 3» |
| Una etiqueta sobre la persona | El hecho, con su fuente y su fecha |

Es un **conteo verificable**, no una opinión. Dice exactamente lo mismo al CEO que teme que le
mientan —de hecho se lo dice mejor, porque puede ver dónde— y no pone a Assertive a firmar un juicio
de carácter.

> ### ✅ Decidido (2026-08-14)
>
> **No hay índice.** Va **una línea de apoyo**, factual, con el conteo y la fuente. Nada que
> puntúe, califique ni etiquete a la persona. No lo reabras ni propongas un porcentaje "porque se
> ve mejor": la línea es el entregable.

---

## 3. Los cambios

### T-1 · La llamada de referencia

Migración versionada nueva, `V010__reference_check.sql`. Una tabla, una fila por empleo, como
`job_interview`:

```
reference_check
  job_id                  integer NOT NULL UNIQUE REFERENCES job(id)
  contacted_at            timestamptz NULL      -- cuándo se hizo la llamada
  outcome_code            char(1)     NOT NULL  -- ver catálogo abajo
  verified_rating_code    char(1)     NULL REFERENCES supervisor_rating(code)
  verified_position       varchar(200) NULL
  verified_dates_match    boolean      NULL
  notes                   text         NULL
  created_at/by, updated_at/by
```

**`outcome_code` es lo que hace honesta a la tabla**, y va a su propio catálogo
(`reference_outcome`), como todo catálogo en este proyecto:

| Código | Significado |
|---|---|
| `P` | Pendiente — todavía no se ha llamado |
| `C` | Contactado — se habló con la persona |
| `N` | No se logró contactar |
| `R` | Se negó a dar referencia |

**Esto importa más de lo que parece.** Sin él, "no hay dato" y "el jefe no quiso hablar" son
indistinguibles, y son cosas muy distintas para quien lee la hoja. Un jefe que se niega a dar
referencia es información, no ausencia de información.

`verified_rating_code` es nullable a propósito: sólo tiene sentido cuando `outcome_code = 'C'`.
Ponele un `CHECK` que lo garantice — no se guarda una calificación verificada de una llamada que
nunca ocurrió.

**No guardes la comparación.** Si declaró 5 y la referencia dijo 3, eso se calcula al leer. El
`CLAUDE.md` es explícito: los datos derivados no se almacenan. Guardar "coincide: false" crea un
segundo lugar donde vive el mismo hecho.

Función `fn_crud_reference_check` con el patrón de siempre, y la lectura por postulación que
devuelva, por cada empleo: lo declarado, lo verificado, el resultado de la llamada, y **si coinciden
— calculado**.

**Criterio de aceptación.** Un test que siembre un empleo con calificación declarada, registre una
llamada con otra calificación, y afirme que la lectura marca la discrepancia. Otro con
`outcome_code = 'N'` que afirme que **no aparece como discrepancia**: no haber podido llamar no es
lo mismo que una contradicción. Y uno que intente guardar `verified_rating_code` con outcome `N` y
afirme que el `CHECK` lo rechaza.

### T-2 · La pantalla de la reclutadora

Va **dentro de la evaluación**, en la sección de entrevista por empleo, que es donde ya están los
hallazgos de ese mismo empleo. No es una pantalla nueva.

Por cada empleo, junto a lo que el candidato declaró: el resultado de la llamada, la calificación
verificada y las notas. **La calificación declarada tiene que estar visible al registrar la
verificada** — si hay que recordarla, el sesgo de confirmación hace el resto.

Se guarda con `useAutosave`, como el resto de la evaluación: se llena mientras se habla por
teléfono.

Usá `ScaleInput` para la calificación verificada — ya existe, es la misma escala, y ya resuelve la
navegación por teclado.

### T-3 · En el entregable del cliente

En la hoja que recibe el cliente, **una línea de hecho, no un índice**:

> **Referencias verificadas** — 3 de 4 contactadas · 2 coinciden con lo declarado · 1 difiere
> (Logística Central: declaró 5, la referencia calificó 3)

Y en la cronología escrita, por empleo, la columna de lo verificado junto a lo declarado.

**Reglas de la hoja que aplican:**

- **Sin color de semáforo sobre la persona.** El arco verde→rojo está reservado a la escala de
  desempeño, que viene del catálogo y significa otra cosa.
- Si una referencia no se contactó, **se dice**: "no se logró contactar" ocupa su renglón. Una
  celda vacía se lee como que no se intentó.
- No aparece nada que la reclutadora no haya registrado. La hoja no infiere.

**Criterio de aceptación**: generar el PDF de un candidato con cuatro empleos —uno contactado y
coincidente, uno contactado y discrepante, uno no contactado, uno pendiente— y verificar **sobre el
PDF** que los cuatro estados se distinguen y que ninguno se lee como los otros.

---

## 4. Lo que NO hay que hacer

- **No calcular ni imprimir un «índice de honestidad»** salvo que el usuario lo pida
  explícitamente después de leer la sección 2.
- **No almacenar la comparación.** Se calcula.
- **No mezclar "no contactado" con "discrepante".**
- **No inventar códigos de error** ni usar `42201`, que es un cajón.
- **No crear una pantalla nueva** para esto: va en la evaluación.
- **No mencionar a ninguna IA** en commits, PR ni issues.

---

## 5. Verificación

```bash
dotnet build && dotnet test
npx tsc --noEmit; echo "tsc exit=$?"
npx vitest run
npm run build
```

Salida literal, `git status --short`, y el enlace a GitHub Actions en verde. Cada test nuevo se
rompe a propósito y se confirma que falla.

La pantalla de la evaluación y la hoja se tocan con la skill `impeccable`: son superficies con
diseño ya establecido, así que basta `/impeccable polish` sobre lo que agregues — pero leé
`PRODUCT.md` y `DESIGN.md` antes, sobre todo los principios 1 y 2, que son los que este módulo pone
a prueba.
