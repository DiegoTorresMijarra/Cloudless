# Prompt de arranque — Implementación local de E0 Fundaciones (lo pendiente)

Prompt para la sesión de **implementación** de lo que queda de la épica E0 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La Fase 0 (PR #1, [fase-0.md](fase-0.md)) ya dejó la solución, los tests de arquitectura, la CI y el compose de infraestructura; quedan seis issues. Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** lo pendiente de la épica **E0 Fundaciones** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código, configuración y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues pendientes de `issues/00-fundaciones/`: **0011**, **0012**, **0013**, **0014**, **0015** y **0099**. Son la base que piden E1 y las épicas siguientes:
- observabilidad del Host con OpenTelemetry, logs estructurados y `/health/ready` (0011);
- el servidor en el compose con su Dockerfile definitivo, el perfil `proxy` con Caddy y `ForwardedHeaders` de confianza (0012);
- el pipeline de release con la imagen del servidor y los binarios del agente PC (0013);
- la base de pruebas E2E con Playwright contra el stack en contenedores (0014);
- la validación de la variante Docker-in-Docker de la CI en un runner real (0015);
- las reglas de paquetes NuGet por capa en los tests de arquitectura (0099, Q13).

Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde (0013 y 0015 tienen además una parte manual en la CI, ver más abajo).

## Antes de escribir código

1. **Comprueba en el código qué existe**, no en la documentación. Al escribir este prompt (2026-11-23):
   - el Host (`src/Server/DeviceCloud.Host/Program.cs`) solo expone `/health`; no hay paquetes de OpenTelemetry en `Directory.Packages.props` (0011 pendiente);
   - `deploy/docker-compose.yml` tiene PostgreSQL y los perfiles `seaweedfs` y `rustfs`, sin el servidor, sin perfil `proxy` y con el bloque `/media` comentado; el Dockerfile del Host es el mínimo de la Fase 0 (0012 pendiente);
   - en `.github/workflows/` solo está `ci.yml`, sin `release.yml` (0013 pendiente);
   - `tests/E2E/` y `tests/Contracts/` solo tienen un README (0014 pendiente; el proyecto de contratos lo crea el spike 0001, no E0);
   - la variante `integration-dind` de `ci.yml` no se ha ejecutado nunca (0015 pendiente);
   - `tests/Architecture.Tests` tiene `ProjectDependencyRules` y `TypeDependencyRules`, pero no `PackageDependencyRules` (0099 pendiente);
   - ningún módulo tiene código de negocio y ningún spike tiene resultado registrado (hay material preparado en `spikes/s3-android/` y `spikes/s4-usb-docker/`).

   Si algo de esto ya no es así (otra sesión lo hizo), dímelo y quita ese issue del alcance.
2. Lee, en este orden: `CLAUDE.md`; `docs/README.md` y `docs/roadmap.md`; los seis issues; `README.md` y `deploy/README.md`; la [arquitectura §1 y §2](../research/03-arquitectura-propuesta.md); ADR-0002, ADR-0003, ADR-0005, ADR-0010, ADR-0017, ADR-0018, ADR-0019, ADR-0022 y ADR-0031 (sustituye a ADR-0011, que cita 0013); la plantilla `docs/templates/issue.md`; en `docs/research/05-preguntas-resueltas.md` (resueltas; se consultan por id), Q12, Q13, Q30 y Q35.
3. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código. Incluye las de la sección final.

## Prerrequisitos y orden por fases

E0 no depende de ninguna otra épica ni de ningún spike para empezar: solo del esqueleto de la Fase 0, que ya está en `master`. La tabla sale de las dependencias declaradas en los issues (`depende_de`), comprobadas con un script al escribir este prompt: todas existen, tienen número menor y no hay ciclos.

| Fase de E0 | Issues | Necesita implementado antes |
|---|---|---|
| **A. Independientes** | 0099, 0011, 0015 | Nada (solo la Fase 0) |
| **B. Servidor en el compose** | 0012 | Nada. Dos partes dependen de resultados de spikes que todavía no existen (ver abajo) |
| **C. Release y E2E** | 0013, 0014 | 0012 |

Orden recomendado y motivos:
- **0099 primero**: E1 es la primera épica que añade paquetes (EF Core, Npgsql, OpenIddict, Argon2) y conviene que las reglas por capa ya estén en verde antes.
- **0011** antes de que llegue la autenticación: la convención de logs sin secretos es la que usan 0039 (E1) y 0303 y 0308 (E8).
- **0012 → 0014 → 0013**: el stack en contenedores es la base del E2E, y el release construye la misma imagen.
- **0015** cuando quieras: no bloquea nada, pero necesita ejecutar la CI en GitHub (ver Límites).

Qué desbloquea cada uno (dependencias declaradas en otras épicas):

| Issue | Lo esperan |
|---|---|
| 0099 | E8 0279 (regla por proyecto de `MetadataExtractor`), E9 0333, E10 0352 |
| 0011 | E1 0039, E8 0303 y 0308 |
| 0012 | E0 0013 y 0014; E1 0039, 0040, 0073 y 0448; E6 0212; E7 0254; E8 0295; E10 0363 y 0373 |
| 0013 | E6 0209 (paquetes del agente en la release) |
| 0014 | E1 0035 (y con él las pantallas de E1); E8 0297; E9 0343; E10 0395; E11 0446 |
| 0015 | Ninguno |

**PRs**: los seis issues en una rama y un PR. Si 0015 depende de que yo lance la CI y no hay resultado, deja 0015 fuera del PR y dilo en «Siguiente paso».

### Qué depende de spikes

- **S1** (0002, sin resultado): fijar la etiqueta de la imagen del motor de Blobs en el compose. Mientras no haya resultado, deja `latest` con el comentario actual y usa el perfil `rustfs` de los escenarios de 0012 en las pruebas. 0014 arranca «el blobstore por defecto según 0002»: usa el mismo perfil.
- **S4** (0007 y 0008, sin resultado): el montaje `/media` con `rslave` (ADR-0019). Sin resultado de 0008, el bloque se queda **comentado**, como dice 0012.
- **S2, S3, S5**: no afectan a E0.

## Reglas que aplican (de `CLAUDE.md` y ADR-0002)

- El Host es la única raíz de composición. Ningún módulo referencia paquetes de OpenTelemetry (lo comprueba la arquitectura de 0011). Los módulos siguen vacíos: E0 no escribe código de negocio.
- Configuración por variables de entorno, sin secretos en el repositorio (`deploy/.env.example` solo con valores de ejemplo; `.env` en `.gitignore`).
- Contenedor del servidor sin root y con sistema de ficheros de solo lectura salvo los volúmenes declarados.
- `ForwardedHeaders` **desactivado por defecto**; activado sin proxies de confianza, el Host no arranca (Q35).
- Nunca se registran tokens, contraseñas, hashes ni contenido de ficheros en los logs.
- Los tests de arquitectura (`tests/Architecture.Tests`) deben seguir en verde, con un canario por regla nueva (0099).
- Vocabulario del glosario. Código, identificadores y commits en inglés; documentación en español.
- Conventional Commits (`feat:`, `test:`, `fix:`, `docs:`, `chore:`, `ci:`), agrupados por issue, terminando con las líneas de atribución que tengas configuradas.
- Toda decisión que tomes y no esté en la documentación va al PR en una sección «Decisiones tomadas por el agente». Si cambias el uso de `deploy/` o de la CI, actualiza `README.md` y `deploy/README.md` en el mismo PR.

## Límites

- **No edites ningún ADR.** Si discrepas de un ADR o de la especificación, añade una fila a la tabla de preguntas abiertas de `docs/research/04-handoff-especificador.md` (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición y comprueba después que es contigua y sin duplicados.
- No añadas dependencias NuGet, npm, imágenes, herramientas ni acciones de CI que no estén en los issues o en los ADRs sin preguntarme. Lo que E0 sí puede usar:
  - OpenTelemetry para .NET (extensiones de hosting, instrumentación de ASP.NET Core, HttpClient y runtime, exportadores OTLP y de consola, y el exportador en memoria solo en los tests), en el CPM (0011);
  - el proveedor de consola JSON de .NET, **sin Serilog** (decisión de 0011);
  - Caddy en el perfil `proxy` (Q12, 0012);
  - Playwright con Chromium y Node 22 en `tests/E2E` (ADR-0017, 0014);
  - `actionlint` en la CI (0013) y las acciones de GitHub para publicar en GHCR y crear la release;
  - Testcontainers (ya en el CPM) también para construir la imagen del servidor en el test de humo de 0012.
- **Nada contra recursos compartidos sin mi permiso**: no empujes etiquetas `v*` ni publiques nada en GHCR ni en las releases de este repositorio; la prueba manual de 0013 se hace en un fork o repositorio de pruebas, y la lanzo yo o me pides permiso. Para 0015, pídeme permiso antes de lanzar `gh workflow run ci.yml -f use_dind=true` o de cambiar la variable de repositorio `USE_DIND`.
- No implementes nada de otras épicas: ni el servicio de la PWA desde el Host (0035, E1), ni el volumen de staging de E4 (0105), ni el secreto del certificado del anillo (0448, E1), ni el cliente de PostgreSQL en la imagen (0363, E10), ni instaladores, minisign o catálogo de paquetes del agente (E6, 0209). Deja los huecos documentados donde el issue lo pide (APK de E7 en 0013).
- No toques `src/Agents/` más allá de lo que necesite el `dotnet publish` de 0013: el modelo de ejecución del agente lo cambia E6 (ADR-0031).

## Cómo ejecutar build y tests en local

Requisitos: .NET SDK 10 (`global.json`), Node 22 con npm, Docker Engine o Docker Desktop en marcha con `docker compose` v2 (Testcontainers usa el socket local; no hace falta DinD).

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release
dotnet test tests/Architecture.Tests -c Release             # proyectos, tipos y, con 0099, paquetes por capa
dotnet test tests/Integration -c Release                    # Testcontainers: postgres:17-alpine; 0011 (exportador en memoria) y 0012 (ForwardedHeaders, humo de la imagen)

cd src/Web/devicecloud-pwa && npm ci && npx ng build && npx ng test --no-watch

cd deploy && cp .env.example .env                           # cambia los valores de ejemplo
docker compose config                                       # 0012: también con --profile seaweedfs, --profile rustfs y --profile rustfs --profile proxy
docker compose --profile rustfs up -d --wait                # 0012: postgres, motor de Blobs y devicecloud-server healthy
docker compose --profile rustfs down -v

cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # 0014 (levanta y espera el stack)
docker run --rm -v "$PWD:/repo" -w /repo rhysd/actionlint:latest                   # 0013, desde la raíz
```

- La primera ejecución descarga `postgres:17-alpine` y las imágenes del motor de Blobs; puedes adelantarlo con `docker pull`.
- Si usas Docker sin root o Colima/Podman, configura `DOCKER_HOST` (y `TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE` si hace falta) antes de `dotnet test`.
- En Windows, ejecuta los scripts y `docker compose` desde Git Bash o WSL; los escenarios de usuario no root y sistema de ficheros de solo lectura se comprueban sobre el contenedor Linux.
- Antes de cada push, lo mismo que la CI (`.github/workflows/ci.yml`): build, unitarios, arquitectura, integración y frontend; con 0012, además `docker compose config` por perfil, y con 0014, el job `e2e` (solo en `push` a la rama por defecto y en `workflow_dispatch`).

## Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error (y, en 0099, los canarios que deben fallar), en las capas que pide su tabla «Tests requeridos».
- Tests de arquitectura en verde; build sin avisos (`TreatWarningsAsErrors`).
- `README.md`, `deploy/README.md` y `deploy/.env.example` al día con el compose, los perfiles, OTLP y la release; `issues/README.md` sin cambios de numeración.
- 0013: `actionlint` en verde en la CI y el resultado de la release de prueba (fork o repositorio de pruebas) en el PR. 0015: el resultado de la ejecución con `use_dind=true` y la variante elegida documentados en `README.md`, o la constancia de que no es viable en runners hospedados.
- Al cerrar la épica: `docker compose --profile rustfs up -d --wait` deja el servidor healthy, el humo de Playwright pasa contra ese stack y las reglas de paquetes protegen los once módulos de ADR-0022.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Integración:
  > PR hacia `master`. Si la sesión la dirige la skill `/pm`, integra el PM con su política (sin bloqueantes, CI en verde sobre el mismo commit y diff verificado). En una sesión manual, lo apruebo yo.

## Preguntas que afectan a E0

Todas las preguntas de la tabla del handoff que tocan E0 están resueltas. Lo que sigue son las resoluciones que aplican y los huecos detectados al escribir este prompt, cada uno con la propuesta por defecto:

| Pregunta | Qué hacer al implementar |
|---|---|
| Q12 (compose único y perfil `proxy` con Caddy), Q35 (`ForwardedHeaders`) | **Resueltas**: como están en 0012 (IP fija de Caddy en `KnownProxies`, `ForwardLimit = 1`, el Host no arranca si se activa sin proxies) |
| Q13 (paquetes por capa) | **Resuelta**: 0099. La lista concreta de paquetes prohibidos es decisión local: regístrala en el PR. No adelantes las reglas por proyecto de otras épicas (0279, 0333, 0352) |
| Q30 (la PWA la sirve el Host desde E1) | **Resuelta**: 0035 hace que el Host sirva la salida de `ng build`. Como E0 va antes que 0035, el humo de 0014 usa la **alternativa de pruebas** que prevé su nota (un contenedor nginx con esa salida); la propuesta por defecto es esa, sin adelantar el trabajo de 0035 |
| Registro de la ruta de los tickets de descarga en Caddy (hueco) | `deploy/README.md` (nota de E5) dice que 0012 deja configurado que Caddy no registre la ruta de `/api/content/*`, pero el alcance de 0012 no lo recoge. Propuesta por defecto: incluirlo en el `Caddyfile` de 0012 (es local y reversible) y anotarlo en el PR |
| `/metrics` en 0011 (hueco) | Exponer `/metrics` exige el exportador Prometheus para ASP.NET Core de OpenTelemetry, que hasta ahora se ha publicado como versión preliminar (compruébalo al fijar versiones). Propuesta por defecto: publicar métricas solo por OTLP y dejar `/metrics` como opción desactivada que responde `404` (el escenario de 0011); si quieres `/metrics` activable ya, dime si aceptas ese paquete |
| ADR-0011 citado en 0013 (sustituido por ADR-0031; texto de 0013 reescrito en la auditoría de coherencia del 2026-11-24) | No cambia el alcance de 0013: binarios autocontenidos `win-x64` y `linux-x64` con SHA-256. Los paquetes MSI, `.deb` y `tar.gz` y la firma minisign son de E6 (0209) |
| S1 y S4 sin resultado | Etiqueta del motor sin fijar y bloque `/media` comentado, como dice 0012 |

Si al implementar ves un problema, pregúntame antes de desviarte.
