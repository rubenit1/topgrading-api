# topgrading-api

API de la plataforma Topgrading Snapshot (Assertive Selection).
Documentación funcional y de arquitectura: repo `Topgrading` (`ARQUITECTURA.md`, `PLAN.md`, `CLAUDE.md`).

## Requisitos

- .NET 8 SDK
- Docker (Postgres local, Flyway y los tests de integración)

## Levantar el entorno

```bash
docker compose up -d db      # Postgres en localhost:5433
docker compose up flyway     # aplica db/migration
```

## Configuración local

**Ninguna credencial va en el repo**, ni siquiera las de desarrollo — así el patrón nunca
se normaliza y nadie termina commiteando una cadena de staging por costumbre.

```bash
cd Topgrading.Api
dotnet user-secrets init
dotnet user-secrets set "Jwt:Key" "<cadena aleatoria de 32+ bytes>"
dotnet user-secrets set "ConnectionStrings:DefaultConnection" \
  "Host=localhost;Port=5433;Database=topgrading;Username=topgrading;Password=devonly"
```

La contraseña de Postgres local sale de `POSTGRES_PASSWORD` (archivo `.env`, ya ignorado);
si no está definida, `docker-compose` usa `devonly`.

## Correr

```bash
dotnet run --project Topgrading.Api    # https://localhost:xxxx/swagger
dotnet test                            # unitarios + integración (Testcontainers)
```

Los tests de integración levantan su propio Postgres efímero y aplican las mismas
migraciones que Flyway; no dependen del `docker compose up`.

## Migraciones

`db/migration/`, convención Flyway: `V001__descripcion.sql` versionadas,
`R__fn_crud_x.sql` repetibles. **Una migración aplicada no se edita** — se corrige
con una versión nueva.
