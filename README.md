# Device Cloud

Nube autoalojada para dispositivos (Android, Windows, Linux) que corre en un servidor doméstico: backup incremental programado, versionado, árbol de Espacios y dispositivos con permisos, export a discos externos, réplica opcional a nubes y gestión por IA vía MCP.

El proyecto está en **fase de especificación**: hay un esqueleto que compila, sin funcionalidad de negocio. Empieza por [`docs/README.md`](docs/README.md) y [`CLAUDE.md`](CLAUDE.md).

## Requisitos

- .NET SDK 10 (`global.json`)
- Node 22 y Angular CLI 22 (para la PWA)
- Docker (tests de integración con Testcontainers y `deploy/`)

## Estructura

```
src/Server/DeviceCloud.Host         composición, /health, Dockerfile
src/Server/Modules/<Modulo>/        Domain, Application, Infrastructure, Contracts (11 módulos)
src/Server/Adapters/                BlobStore.S3/FileSystem, Replication.S3/LocalDisk, Identity.OpenIddict, Import.Takeout
src/Server/Inbound/                 Api, Upload (tus), Mcp, Jobs
src/Shared/                         Contracts y Client (usados por el agente PC)
src/Agents/DeviceCloud.Agent.Pc     Worker Service (Windows y Linux)
src/Web/devicecloud-pwa             PWA Angular
tests/                              Architecture.Tests, Unit, Integration (xUnit); Contracts (README) y E2E (Playwright, ver tests/E2E/README.md)
deploy/                             docker-compose.yml, .env.example y README de uso
spikes/                             material de los spikes S3 y S4
issues/                             backlog (spikes y E0)
docs/                               investigación, ADRs, plantillas
```

## Compilar y probar

```bash
dotnet build DeviceCloud.slnx -c Release          # TreatWarningsAsErrors: debe terminar sin warnings
dotnet test tests/Unit -c Release
dotnet test tests/Architecture.Tests -c Release   # reglas de dependencia hexagonal (ADR-0002, ArchUnitNET)
dotnet test tests/Integration -c Release          # requiere Docker (Testcontainers)
```

Frontend:

```bash
cd src/Web/devicecloud-pwa
npm ci
npx ng build
npx ng test --no-watch
```

## Infraestructura local (docker compose)

```bash
cd deploy
cp .env.example .env                                  # cambia los valores de ejemplo
docker compose up -d                                  # solo PostgreSQL
docker compose --profile seaweedfs up -d              # PostgreSQL + SeaweedFS (S3 en :9000)
docker compose --profile rustfs up -d                 # PostgreSQL + RustFS (S3 en :9000)
```

Activa un solo perfil de blobstore a la vez (mismo puerto). El motor definitivo se decide en el spike S1 (ADR-0005).

Servidor en contenedor (`devicecloud-server`, issue 0012), desde `deploy/`:

```bash
docker compose --profile rustfs up -d --build         # servidor + PostgreSQL + RustFS; /health en 127.0.0.1:8080
docker compose --profile rustfs --profile proxy up -d # añade Caddy (HTTPS) delante del servidor
deploy/verify-compose.sh all                          # escenarios de compose ejecutables (config, stack, proxy, exclusive)
```

Imagen suelta, desde la raíz del repositorio: `docker build -f src/Server/DeviceCloud.Host/Dockerfile --build-arg VERSION=0.1.0 -t devicecloud-server .`. Detalles en [`deploy/README.md`](deploy/README.md).

## CI

`.github/workflows/ci.yml`: build, tests unitarios y de arquitectura, `docker compose config` por perfil, integración (socket del runner; variante Docker-in-Docker activable con `workflow_dispatch` o la variable de repositorio `USE_DIND=true`) y frontend.
