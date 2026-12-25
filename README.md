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
src/Agents/DeviceCloud.Agent.Pc     agente PC, ejecutable devicecloud-agent (Windows y Linux)
src/Web/devicecloud-pwa             PWA Angular
tests/                              Architecture.Tests, Unit, Integration, Contracts (xUnit); E2E (Playwright, ver tests/E2E/README.md)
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
dotnet test tests/Contracts -c Release            # suites de contrato; los motores S3 requieren Docker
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

`.github/workflows/ci.yml`: build, tests unitarios y de arquitectura, `docker compose config` por perfil, integración (repartida por módulo en trabajos paralelos), contrato y frontend.

Integración, dos variantes (ADR-0017):
- **Por defecto (`integration` y `contracts`)**: Testcontainers usa el socket Docker del runner. Úsala siempre que el runner tenga Docker (runners hospedados por GitHub, autoalojados normales).
- **Docker-in-Docker (`integration-dind`)**: se activa con `workflow_dispatch` (`use_dind=true`) o la variable de repositorio `USE_DIND=true`. Para runners sin socket Docker utilizable. El job corre dentro de un contenedor `dotnet/sdk` en la misma red que el servicio `docker:dind` (`DOCKER_HOST=tcp://docker:2375` se exporta dentro de los scripts de los pasos, partiendo de `DIND_HOST`, y `TESTCONTAINERS_HOST_OVERRIDE=docker`). Trampa: `DOCKER_HOST` no puede declararse en ningún `env:` del job, porque el runner ejecuta los pasos con `docker exec` desde el host y le pasa ese `env:` a su propio docker, que no resuelve `docker`; e instala el cliente estático de Docker para `ServerImageSmokeTests`. El paso de espera falla en menos de 60 s si el daemon no responde. Ryuk sigue activo (usa el socket del daemon dind); si fallara, `TESTCONTAINERS_RYUK_DISABLED=true`.
  - Resultado: la primera versión (`--network host` en el servicio) falló en «Initialize containers» (run 45786335867: GitHub no admite `--network host` en un service container). La versión final (job en un contenedor `mcr.microsoft.com/dotnet/sdk:10.0` en la red del servicio, `DOCKER_HOST` exportado dentro de los scripts) pasó en un runner hospedado de GitHub: run 45790259911 (CI #112, commit fded216), con todos los tests de `tests/Integration`, incluido el humo de la imagen del servidor, en verde contra `docker:dind`, con Ryuk activo, y el job `integration` por defecto omitido.

## Release (issue 0013)

`.github/workflows/release.yml` se dispara al empujar un tag `vX.Y.Z` o `vX.Y.Z-pre` (por ejemplo `v0.1.0`, `v0.2.0-rc.1`). El filtro de tags de GitHub es un glob laxo, así que el primer job valida el tag con `scripts/validate-release-tag.sh` (probado con `scripts/validate-release-tag.test.sh`) y falla si no encaja (`v1.2`, `1.2.3`, `v1.2.3.4`...). Pasos:

1. **CI completo** reutilizando `ci.yml` (`workflow_call`). Si falla, no se publica nada. El job `e2e` solo corre en push a la rama por defecto y en ejecuciones manuales, igual que `android-instrumented`, y `android-e2e` solo en los PR, en la ejecución diaria y en las manuales: ninguno de los tres forma parte de la puerta del release.
2. **Paquetes del agente PC y APK de Android**: antes de nada, el primer job comprueba que la clave pública de `installers/agent-signing-key.pub` es la real, que la huella de `installers/android-signing-certificate.sha256` está puesta, que están los cuatro secretos y que el `versionCode` no baja; si algo falla no se construye ni se publica nada. Después se construyen el MSI (en Windows), el `.deb`, el `tar.gz` y el APK sin firmar; el job `sign-android` —el único que ve el *keystore*— firma el APK (v2 y v3) y lo verifica, y el job `sign` —el único que ve la clave de minisign— genera `release-manifest.json` y `SHA256SUMS` y firma los cuatro paquetes y el manifiesto (`.minisig`).
3. **Imagen del servidor** en `ghcr.io/<propietario en minúsculas>/devicecloud-server`, construida con el Dockerfile del Host (`VERSION` y `REVISION` como argumentos). Etiquetas `vX.Y.Z` y `latest` (esta solo si el tag no lleva sufijo de prerelease). Lleva dentro esos paquetes y los ofrece en `GET /api/agent-releases`.
4. **Release de GitHub** creada al final, con los paquetes, las firmas, el manifiesto y `SHA256SUMS`, notas generadas a partir de los commits y marcada como prerelease si el tag lleva sufijo. Si GHCR rechaza el push, el job falla con un mensaje claro y no se crea la release.

Las claves, los secretos, la comprobación de una descarga y la firma en local están en [`docs/setup/release-signing.md`](docs/setup/release-signing.md). El sufijo de prerelease no admite guiones: `v1.0.0-rc.1`, no `v1.0.0-rc-1`.

Permisos: `contents: read` por defecto; `packages: write` solo en la publicación de la imagen y `contents: write` solo en la creación de la release.

**APK de Android**: `devicecloud-android-<versión>.apk`, asset de la release e incluido en la imagen. El *keystore* lo crea y guarda el propietario (ADR-0010); si se pierde, la app no se puede actualizar sin desinstalarla.

`actionlint` (imagen `rhysd/actionlint` fijada) valida `.github/workflows/` en cada CI.

### Probar la release en un fork

Nunca se prueba en este repositorio. En un fork con Actions y paquetes habilitados, configura antes las claves ([`docs/setup/release-signing.md`](docs/setup/release-signing.md), mejor unas solo para el fork): la pública en `installers/agent-signing-key.pub`, la huella en `installers/android-signing-certificate.sha256` y los secretos `MINISIGN_SECRET_KEY`, `MINISIGN_PASSWORD`, `ANDROID_KEYSTORE_BASE64` y `ANDROID_KEYSTORE_PASSWORD`. Después:

```bash
git tag v0.1.0-rc.1 && git push <fork> v0.1.0-rc.1
```

Comprueba que el workflow *Release* pasa, que el paquete `ghcr.io/<tu usuario>/devicecloud-server` tiene las etiquetas `v0.1.0-rc.1` (y no `latest`) y que la release está marcada como prerelease con los cuatro paquetes, sus `.minisig`, `release-manifest.json` (con su `.minisig`) y `SHA256SUMS`, y que la imagen del fork los ofrece en `GET /api/agent-releases`. Después borra la release, el tag y el paquete del fork. Resultado de la prueba: pendiente de la ejecución del usuario.
