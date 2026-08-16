# Plan — migraciones de versión pendientes

**Estado: PLAN, NO EJECUTADO.** Decidido el 16/08/2026: se parchea ahora dentro de la versión mayor,
y estas dos migraciones se hacen **después del piloto**.

Auditoría hecha ese día: los dos proyectos de la API quedaron **sin un solo paquete vulnerable**, y
el frontend con ocho avisos cuya exposición real está analizada abajo.

---

## 1. .NET 8 → .NET 10 — tiene fecha, no es opcional

Confirmado en la política oficial de soporte de Microsoft:

| Versión | Tipo | Fin de soporte |
|---|---|---|
| **.NET 8** (la nuestra) | LTS | **10 de noviembre de 2026** |
| .NET 9 | STS | 10 de noviembre de 2026 |
| **.NET 10** | LTS | 14 de noviembre de 2028 |

.NET 8 ya está en **fase de mantenimiento**. Después de noviembre no hay parches de seguridad, y eso
en una plataforma que guarda documentos de identificación y datos laborales no es una deuda técnica,
es una exposición.

**Saltar .NET 9 es deliberado**: es STS y muere el mismo día que .NET 8. Migrar ahí sería trabajo por
nada.

### Cómo hacerlo

- `net8.0` a `net10.0` en los dos `.csproj`, y todos los `Microsoft.*` de 8.0.30 a 10.0.x.
- **La imagen de Docker y la configuración del App Service también cambian.** Es el paso que se
  olvida: el proyecto compila contra .NET 10 y el hosting sigue ofreciendo el runtime 8. Verificar
  `linuxFxVersion` del App Service y el `dotnet-version` del workflow.
- `Npgsql` ya está en 10.0.3 y no bloquea. `Dapper`, `BCrypt.Net-Next` e `ImageSharp` son
  independientes del runtime.
- **Correrlo primero en local contra la base ya migrada**, y recién después tocar el hosting.

### Cómo saber que salió bien

Las 427 pruebas en verde no alcanzan: compilan y corren contra un runtime, no contra el desplegado.
Después del despliegue hay que **recorrer la aplicación de verdad** — ingresar, crear un candidato,
subir una foto, generar el informe y descargar el PDF. Los cambios de runtime rompen en los bordes:
serialización de fechas, cultura, TLS.

---

## 2. Next 15 → Next 16 — cierra las dos vulnerabilidades de producción

`npm audit` da ocho avisos. La mayoría **no llega a producción**, y conviene tenerlo claro para no
migrar por miedo:

| Paquete | Severidad | Exposición real |
|---|---|---|
| `vitest` | Crítica | Ninguna. Es el corredor de pruebas y el fallo requiere su servidor de interfaz escuchando, que no usamos. |
| `vite`, `esbuild`, `@vitest/mocker`, `vite-node` | Alta / moderada | Ninguna. Cadena de desarrollo. |
| `postcss` | Alta | Tiempo de compilación, sobre nuestro propio CSS. |
| `sharp` (CVEs de libvips) | Alta | **Corre en producción** vía `next/image`, pero sólo procesa **nuestros archivos estáticos**: el logo. La foto del candidato no pasa por ahí, va por un `<img>` plano contra la API. Los CVEs necesitan una imagen maliciosa de entrada y no hay vía para meterla. |

`postcss` y `sharp` entran como dependencias de `next`, así que **sólo se cierran subiendo a Next
16**, que es cambio mayor con roturas.

### Qué revisar al hacerlo

- Los `rewrites` de `next.config` y el patrón BFF, que son el corazón de la topología del mismo
  sitio. Si se rompen, el refresh con `SameSite=Strict` deja de funcionar y nadie entra.
- La generación de PDF con `playwright-core`, que depende de cómo se sirven las rutas de impresión.
- Que `/perfil/[id]` siga saliendo **dinámica (ƒ)** y no estática en la salida del build.

---

## Lo que NO hay que hacer

**No correr `npm audit fix --force`.** Instala Next 16 de un salto, sin revisar nada de lo de arriba,
y el primer síntoma sería el inicio de sesión roto en producción.

## Lo que sí quedó al día (16/08/2026)

- Node 22 LTS, consistente en local, CI y Azure (`NODE|22-lts`). Soporte hasta abril de 2027.
- API: `Microsoft.*` en 8.0.30, el último parche de .NET 8 y condición para seguir soportado.
- ImageSharp 3.1.12, Swashbuckle 6.9.0, Testcontainers 4.14.0, xunit 2.9.3.
- **Cero paquetes vulnerables en los dos proyectos de la API.**
