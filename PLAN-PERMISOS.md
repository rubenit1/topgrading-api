# Plan — permisos granulares

**Estado: PLAN, NO EJECUTADO.**

Pedido: poder seleccionar permisos de forma granular, no sólo elegir entre tres roles fijos.

---

## Dónde estamos hoy

No hay tabla de permisos. Hay una tabla `role` con tres filas (`ADMIN`, `RECRUITER`, `CANDIDATE`) y
políticas nombradas en el código —`AdminOnly`, `Staff`, `CandidateOnly`— que se resuelven contra el
claim de rol del token. **El rol es el permiso**, y la pantalla de Usuarios lo dice explícitamente.

Eso no fue un descuido: con tres roles y una sola empresa, una matriz de permisos era complejidad sin
demanda. La demanda ya existe, así que se construye. Pero hay que entrar con los ojos abiertos.

## El único error que no se puede cometer

**Una pantalla de casillas que la API no verifica es peor que no tener nada.** Da la ilusión de un
control que no existe: alguien desmarca "puede eliminar candidatos", la interfaz esconde el botón, y
la petición sigue funcionando con `curl`. Se cree que el permiso está quitado y no lo está.

De ahí la regla que gobierna este plan: **cada casilla de la pantalla corresponde a una comprobación
del servidor, y ninguna casilla existe sin ella.** Si un permiso no se puede verificar en la API, no
se dibuja.

---

## Modelo de datos

Tres tablas. Nombres en singular y `active` para borrado lógico, como todo el esquema.

```
permission        code varchar(60) UNIQUE, name, description, category, active
role_permission   role_id + permission_id  (PK compuesta)
user_permission   app_user_id + permission_id + granted boolean  (PK compuesta)
```

`permission.code` es el identificador estable que el código consulta (`CANDIDATE_DELETE`), y `name`
es lo que lee la reclutadora. **El código nunca decide por el nombre**, misma regla que los códigos
de error.

`user_permission` es la excepción por persona sobre lo que da su rol, con `granted` de tres estados
efectivos: sin fila = lo que diga el rol, `true` = concedido aunque el rol no lo dé, `false` = negado
aunque el rol lo dé. **La negación gana siempre.** Sin esto, "es reclutadora pero no puede borrar" te
obliga a inventar un rol por persona, que es exactamente el desorden que este trabajo evita.

`category` agrupa las casillas en la pantalla (Candidatos, Vacantes, Catálogos, Usuarios, Informes).
Una lista plana de treinta casillas no se puede revisar.

## El catálogo de permisos

**Se deriva de los endpoints que ya existen, no se inventa.** El trabajo previo es recorrer los
controladores y listar qué hace cada uno; cada permiso nuevo nace de una acción real. Un permiso que
no protege ningún endpoint es una casilla que miente.

El seed inicial debe reproducir **exactamente** lo que hoy puede cada rol. El día que esto se
despliegue, nadie gana ni pierde una capacidad. Es la única forma de saber que el cambio de motor no
rompió nada: el comportamiento observable es idéntico y sólo cambia de dónde sale la decisión.

## Cómo se verifica

Las políticas por rol se reemplazan por un requisito por permiso:

```csharp
[Authorize(Policy = Perm.CandidateDelete)]
```

resuelto por un `IAuthorizationHandler` que pregunta por el permiso efectivo del usuario.

**La parte difícil es de dónde sale ese dato, y hay que decidirlo antes de escribir código.** Dos
caminos y sus costos reales:

- **Permisos en el token.** Rápido, cero consultas por petición. Pero un permiso revocado sigue
  vigente hasta que el token caduque: hasta una hora con alguien que ya no debería poder borrar.
- **Consulta por petición, con caché corta en memoria.** Revocación casi inmediata, a costa de una
  consulta cacheada. Con el volumen de esta plataforma —una reclutadora piloto, no miles— el costo es
  irrelevante.

**Recomendación: consulta con caché de 30-60 segundos**, invalidada al guardar permisos. Que quitar
un permiso tarde una hora en surtir efecto es justo el caso en que se quita con urgencia.

## Las tres reglas que evitan el desastre

1. **Nadie se queda fuera de su propia plataforma.** Guardar permisos falla con código propio si la
   operación deja **cero** usuarios activos con el permiso de administrar permisos. Se verifica en la
   función SQL con `FOR NO KEY UPDATE` sobre las filas implicadas, no en C#: dos administradores
   quitándose el permiso a la vez, cada uno viendo al otro como respaldo, dejan la plataforma sin
   nadie. Es exactamente el caso que el proyecto ya obliga a probar con `Task.WhenAll`.
2. **Nadie se amplía a sí mismo.** Un usuario no puede concederse un permiso que no tiene. Sin esto,
   cualquiera con acceso a la pantalla llega a administrador en dos clics.
3. **Todo cambio de permisos va a `audit_event`** con quién, a quién, qué permiso y en qué sentido.
   Es lo primero que se pregunta cuando algo salió mal.

## La pantalla

Vive en Usuarios, en el detalle de cada persona. **Y el texto de esa pantalla hoy afirma lo
contrario de lo que va a ser cierto** — dice que los permisos no se editan uno por uno y que el rol
es el permiso. Ese párrafo se reescribe en el mismo commit que habilita las casillas. Una pantalla
que se contradice con lo que hace es la falla que este proyecto ya arrastró tres veces.

- Casillas agrupadas por categoría, con el estado que da el rol como base visible y la excepción
  marcada como tal: *"Reclutadora · concedido aparte"* / *"Reclutadora · negado aparte"*. Si no se ve
  de dónde viene un permiso, nadie puede auditarlo.
- Un solo botón de guardar, no autoguardado por casilla. Los permisos se revisan en conjunto.
- La pantalla **no es la autoridad**: si la API rechaza, la casilla vuelve. Nada de estado optimista
  en una pantalla de seguridad.
- El propio usuario ve sus permisos en gris y con la razón: no puede editarse a sí mismo.

## Definición de terminado

Además de lo que exige `CLAUDE.md` para cualquier endpoint:

1. **Una prueba por permiso**: con él, la acción responde 200; sin él, 403 o 404 según la precedencia
   del proyecto. Un permiso sin esa pareja de pruebas no está implementado, está dibujado.
2. **Prueba de equivalencia del seed**: para cada rol, el conjunto de acciones permitidas antes y
   después del cambio es el mismo. Es la red que sostiene todo el trabajo.
3. **Prueba de concurrencia** del último administrador con `Task.WhenAll`.
4. **Prueba de que la negación gana** sobre lo que concede el rol.
5. **Prueba de que nadie se amplía a sí mismo.**

## Lo que hay que preguntar antes de construir

1. **¿Qué permisos quiere Assertive de verdad?** Este plan describe el motor; el catálogo sale de una
   conversación con Daphnee sobre qué debería poder hacer una reclutadora y qué no. Sin eso se
   construyen treinta casillas que nadie va a tocar.
2. **¿Roles nuevos, o excepciones por persona?** Si lo que se quiere es "una reclutadora senior que
   además administra catálogos", puede ser un rol nuevo en vez de excepciones sueltas. Los roles se
   revisan mejor que las excepciones.
