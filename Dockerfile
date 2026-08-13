# ── Contenedor de la API ──────────────────────────────────────────────────────
#
# ASP.NET puede correr en App Service como código, sin contenedor. Va en contenedor igual para que
# lo que se prueba y lo que corre en Azure sean la misma cosa, y porque el frontend ya obliga a
# tener un registro de imágenes (Chromium — ver ARQUITECTURA §12).
#
# Las migraciones NO corren desde aquí: las aplica el pipeline antes de publicar esta imagen, para
# que un despliegue se detenga si una migración falla y no queden dos instancias compitiendo por
# migrar al arrancar.

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Primero los .csproj: la restauración se cachea mientras no cambien las dependencias.
COPY Topgrading.Api/*.csproj Topgrading.Api/
COPY Topgrading.Api.Tests/*.csproj Topgrading.Api.Tests/
COPY *.sln .
RUN dotnet restore Topgrading.Api/Topgrading.Api.csproj

COPY . .
RUN dotnet publish Topgrading.Api/Topgrading.Api.csproj -c Release -o /app --no-restore

# ── ejecución ─────────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# Sin privilegios. La imagen de aspnet ya trae el usuario `app`.
USER app

COPY --from=build --chown=app:app /app .

EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080

# Variables obligatorias en producción (Program.cs y los guardas de arranque las exigen):
#   ConnectionStrings__DefaultConnection
#   Jwt__Key
#   Cors__AllowedOrigins__0   ← el origen del frontend
ENTRYPOINT ["dotnet", "Topgrading.Api.dll"]
