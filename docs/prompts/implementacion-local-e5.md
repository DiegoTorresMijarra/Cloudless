# Prompt de arranque — Implementación local de E5 PWA

Prompt para la sesión de **implementación** de la épica E5 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E5 ([epica-05.md](epica-05.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E5 PWA** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/05-pwa/` (0136–0178) siguiendo `docs/modules/pwa.md`, `docs/modules/settings.md` y las secciones «Ampliaciones de E5» de `storage.md` (§12), `ingest.md` (§12), `backup.md` (§14), `identity.md` (§12) y `authorization.md` (§14): ajustes de negocio en la base de datos, listados filtrados por `read`, búsqueda, tickets de descarga y contenido servido de forma segura, ZIP de carpetas, mover entre Espacios, conflictos de nombre, subida interactiva por tus, Ejecuciones que retienen cuota, panel de salud, aviso de restablecimiento y todas las pantallas de la PWA con Tailwind CSS y el Angular CDK. Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde (integración para el servidor, E2E de Playwright con axe para las pantallas).

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Para cada fase de abajo, verifica que existen los tipos, tablas, endpoints y pantallas que nombran sus issues previos (p. ej. `IAuthorizationQueries.AuthorizeManyAsync` de 0094, `IStorageIngestion` con la reserva de cuota de 0100–0103, el endpoint tus y el cliente tus de pruebas de 0115–0117, `IBackupQueries` de 0127, el armazón de la PWA de 0035, la base de E2E de 0014). Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de otras épicas en esta sesión (una épica por PR).
2. **Lectura del PM (una vez, al planificar la épica).** Lee, en este orden: `CLAUDE.md`; de `docs/README.md`, solo «Notas sobre ADR aceptados»; de `docs/roadmap.md`, solo lo que afecta a E5: sus filas en «Estado» y en «Dependencias entre épicas», los párrafos de «Estado» que la nombran y las filas de «Qué spike bloquea qué» que la citan; `docs/modules/pwa.md` y `settings.md` enteros; de los demás módulos, estas secciones (las ampliaciones de E5 y las que citan sus issues): `identity.md` §12; `storage.md` §2.6, §2.7, §6.4, §6.5, §6.9, §12, §13.1; `authorization.md` §5.3, §5.5, §7.1, §7.10, §8.4, §10.1, §14; `backup.md` §7.1, §14; `ingest.md` §6, §12; `protocolo-backup.md` §6; ADR-0002, ADR-0003, ADR-0007, ADR-0012, ADR-0017, ADR-0022, ADR-0023, ADR-0025, ADR-0027, ADR-0028, ADR-0029 y ADR-0030; la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar y los de E1–E4 de los que dependen; las preguntas abiertas de `docs/research/04-handoff-especificador.md` y, por id, las resueltas de `docs/research/05-preguntas-resueltas.md` (Q85–Q93 y las que se abran después). Los workers y los revisores no hacen esta lectura: leen solo lo de [«Lectura del worker y del revisor (por issue)»](#lectura-del-worker-y-del-revisor-por-issue).
3. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

### Lectura del worker y del revisor (por issue)

Los workers y los revisores no repiten la lectura del PM. Cada uno lee solo esto, y por partes:
- el issue o los issues que le encarga el PM;
- las secciones de `docs/modules/` que el issue enlaza o cita por §, más las que el PM liste en el encargo: localízalas con `grep -n '^#' docs/modules/<módulo>.md` y léelas con `offset`/`limit`, nunca el fichero entero;
- solo los ADR de la cabecera `adrs:` del issue;
- las preguntas que cite el issue, buscadas por id (`grep -n '### Q45' docs/research/05-preguntas-resueltas.md`) y leídas con `offset`/`limit`; si una no está ahí, sigue abierta: pregunta al PM;
- la sección [«Reglas de la épica»](#reglas-de-la-épica) de este prompt y las líneas del resto del prompt que nombran su issue (`grep -n '<número>' docs/prompts/implementacion-local-e5.md`).

No leen `docs/README.md`, `docs/roadmap.md`, el handoff ni documentos de módulo enteros.

## Prerrequisitos y orden por fases

Lo mínimo que tiene que existir ya, además del esqueleto de la Fase 0 (solución, tests de arquitectura, CI, compose). La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues, calculado con un script al especificar E5 (cada fase añade a lo de las anteriores):

| Fase de E5 | Issues de E5 | Necesita implementado antes |
|---|---|---|
| **A. Ajustes de negocio** | 0136–0138 | Spike 0001 (proyecto `tests/Contracts`). E1: 0016–0026, 0028–0031 y 0033. E2: 0041–0045 y 0048–0050. E4: 0104–0107 |
| **B. Servidor de Storage** (revalidación del Espacio, filtrado, búsqueda, tickets, ZIP, mover entre Espacios, conflictos) | 0139–0145 y 0178 (0178 antes que 0143) | Lo anterior + spike 0005 (versión de `tusdotnet`). E2: 0046, 0051–0066 y 0068. E3: 0074–0079, 0083–0086, 0091, 0092 y 0094. E4: 0100, 0101, 0103 y 0108–0116 (la decisión D5 se aplica también al `link` y a la subida de los backups) |
| **C. Subida interactiva, Backup e Identity** | 0146–0151 | Lo anterior + E0: 0012. E1: 0027 y 0040. E4: 0102 y 0117–0127 |
| **D. Base de la PWA y explorador** | 0152–0162 | Lo anterior + E0: 0014 (base de E2E). E1: 0035 (armazón de la PWA). E3: 0087 |
| **E. Administración, backup y cuenta en la PWA** | 0163–0172 | Lo anterior + E1: 0036 y 0037 (pantallas de usuarios y Dispositivos). E2: 0067 y 0069. E3: 0080–0082, 0089 y 0090 |
| **F. Verificación** | 0173–0177 | Lo anterior + E4: 0129 y 0134 (modelo de propiedades de la reserva y ganchos de pausa) |

Ningún issue depende de otro de una fase posterior, todas las dependencias declaradas tienen número menor y no hay ciclos (comprobado con el mismo script, recalculado tras la revisión del PR #12). **Excepción de orden**: 0178 se creó en la revisión con el número siguiente libre y se implementa en la fase B **antes que 0143**; 0143 y 0173 lo dicen en sus notas en lugar de en `depende_de`. **No hacen falta** para E5: los spikes S2, S4 y S5 y la medición 0006 (0002–0004, 0006–0010), 0047 (adaptador S3 de producción: E5 funciona con FileSystem; con S3, el panel de salud muestra el disco como «no disponible», Q92), E0 0011, 0013, 0015 y 0099, E1 0032, 0034, 0038, 0039, 0073 y 0135, E2 0071, E3 0088, 0093 y 0095–0098, y E4 0128 y 0130–0133.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- 0136 → 0137 → 0138: Settings primero; cuando 0138 cambie los adaptadores de ajustes de los módulos, las suites de Identity, Storage, Backup e Ingest tienen que seguir en verde sin cambios.
- 0139 cambia contratos de E2 y E3: los escenarios de lectura de 0052, 0057, 0061, 0066, 0084, 0085 y 0086 que esperaban `403` sin `read` pasan a `404` ([Q90](../research/05-preguntas-resueltas.md#q90)). Actualiza esos tests en el mismo PR y dilo en la descripción.
- 0143 cambia contratos de E2: los escenarios de 0041 y 0053 que esperaban `409 cross_space_move_not_supported` dejan de esperarlo. Actualiza esos tests en el mismo PR y dilo en la descripción.
- 0178 antes que 0143: leer el `SpaceId` tras bloquear y revalidar el bloqueo de árbol (storage.md §12.11) en mover, papelera, restaurar, purgar, eliminar un Espacio y en todo camino que cargue contadores. 0143 hace mutable el Espacio de un Nodo y 0144 tiene que ir justo después.
- 0145 cambia un contrato de E2 por decisión del usuario (D5): todo `CommitVersion` sobre un `File` existente exige también `write` sobre ese `File`, también en el backup. Actualiza los tests de 0055, 0114 y 0116 afectados y dilo en el PR.
- 0145 → 0146 → 0147: los conflictos de nombre antes de la subida interactiva.
- 0152 instala Tailwind, el CDK, `@angular/localize` y `@axe-core/playwright` (si 0035 no instaló ya los dos primeros) y fija la CSP de la PWA; todas las pantallas lo usan. 0158 instala `tus-js-client` (ADR-0030, Q85) y solo lo importa su adaptador de `TusUploader`.
- 0145 añade también `CommitVersionRequest.MakeCurrent` (Q89), que 0147 usa en todas las subidas interactivas; la suite de 0055 (backups, sin `MakeCurrent`) tiene que seguir en verde sin cambios.
- 0173–0177 son de tests: hazlos en cuanto estén sus dependencias, no al final de todo. Si un intercalado o una prueba de seguridad falla, se corrige el issue que lo implementa.

**PRs**: si E1–E4 están completos, toda E5 va en una rama y un PR. Si no, un PR por fase, cada uno solo con issues de E5 y con su lista de issues cerrados.

## Reglas de la épica

Lectura obligatoria del worker y del revisor: todas las secciones que siguen, hasta el final del prompt.

### Reglas que aplican (de `CLAUDE.md` y ADR-0002)

- Monolito modular hexagonal: por módulo `Domain`, `Application` (casos de uso y puertos), `Infrastructure` y `Contracts`. El dominio no referencia infraestructura ni frameworks web. Los adaptadores de entrada (`DeviceCloud.Api`, `DeviceCloud.Upload`, `DeviceCloud.Jobs`) solo llaman a casos de uso.
- Los módulos se comunican solo por `Contracts` o eventos en proceso tras el commit (Q36). Solo las `Infrastructure` de los módulos referencian `Settings.Contracts`; `Settings.Application` solo usa `Identity.Contracts` y `Audit.Contracts`. **Ingest sigue sin referenciar `Backup.Contracts`**.
- En Storage, el **orden global de bloqueos** de storage.md §6.4; el movimiento entre Espacios bloquea los dos Espacios por `SpaceId` y los dos contadores en orden de clave.
- En la PWA: componentes *standalone* con *signals*, sin NgRx; `features/*` no se importan entre sí; nada de `[innerHTML]` ni `bypassSecurityTrust*`; access token solo en memoria; sin `dataGroups` en el *service worker*; todos los textos en el fichero de traducción.
- Los tests de arquitectura (`tests/Architecture.Tests`) y el test de estructura de la PWA deben seguir en verde.
- Vocabulario del glosario (Espacio, Nodo, Versión, Blob, Job, Ejecución, Subida interactiva, Ticket de descarga, Ajuste de negocio…). Código, identificadores y commits en inglés; documentación y textos de la PWA en español.
- Conventional Commits (`feat:`, `test:`, `fix:`, `docs:`, `chore:`), agrupados por issue o por tema, terminando con las líneas de atribución que tengas configuradas.
- Toda decisión que tomes y no esté en la documentación va al PR en una sección «Decisiones tomadas por el agente». Si cambia un contrato, actualiza el documento del módulo afectado en el mismo PR.

### Límites

- **No edites ningún ADR.** Si discrepas de un ADR o de la especificación, añade una fila a la tabla de preguntas abiertas de `docs/research/04-handoff-especificador.md` (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición, nunca con `sed`, y comprueba después que el H1 sigue intacto y que la tabla es contigua y sin duplicados.
- No cambies el stack ni añadas dependencias NuGet o npm que no estén en los ADRs o en las preguntas resueltas sin preguntarme antes. Aprobadas para E5 por ADR-0027: `tailwindcss` (con su integración en el build de Angular), `@angular/cdk`, `@angular/localize` y `@axe-core/playwright`. Aprobada por ADR-0030 (Q85): `tus-js-client`, con versión exacta y solo detrás de `TusUploader`. El ZIP usa `System.IO.Compression`; la búsqueda, la extensión `pg_trgm` de PostgreSQL.
- Las preguntas Q85–Q93 están resueltas (2026-11-07, PR #13); se implementan como dicen los issues. Si cambio algo al revisar el PR, se ajusta en la misma rama.
- No implementes nada de E6 en adelante: ni el agente PC ni la app Android (Capacitor, plugin Kotlin, selector de carpetas del Dispositivo), ni Web Push, ni MCP, ni export o réplica.

### Cómo ejecutar build y tests en local

Requisitos: .NET SDK 10 (`global.json`), Node 22 y npm, Docker Engine o Docker Desktop en marcha (Testcontainers y el stack de E2E lo usan por el socket local; no hace falta DinD).

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release
dotnet test tests/Architecture.Tests -c Release
dotnet test tests/Integration -c Release                     # Testcontainers: postgres:17-alpine (rendimiento y volumen se omiten)
dotnet test tests/Contracts -c Release                       # IBlobStore, IUploadStagingStore (con GetCapacityAsync), protocolo tus
DC_RUN_PERFORMANCE=1 dotnet test tests/Integration -c Release --filter Category=Performance   # 0176 (y 0094), solo a mano
DC_PROPERTY_CASES=2000 dotnet test tests/Integration -c Release --filter Category=Property    # 0174 con más casos, a mano

cd src/Web/devicecloud-pwa && npm ci && npm test && npm run build    # Vitest, test de estructura y build de producción
cd tests/E2E && npm ci && npx playwright install chromium && npx playwright test   # stack con docker compose (base de 0014), axe incluido
```

- La primera ejecución de integración descarga `postgres:17-alpine`; puedes adelantarlo con `docker pull postgres:17-alpine`.
- Si usas Docker sin root o Colima/Podman, configura `DOCKER_HOST` (y `TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE` si hace falta).
- Los E2E crean sus datos por la API (usuarios, Espacios, ACEs, ficheros subidos con un cliente tus de pruebas en Node y Ejecuciones con un agente simulado por HTTP); cada test deja la base de datos como la encontró o usa nombres únicos.
- Antes de cada push: build, unitarios, arquitectura y, si tocas la PWA, sus tests. La integración completa, `tests/Contracts` y el E2E los pasa la CI (`.github/workflows/ci.yml`, lanzada con `workflow_dispatch` al cerrar cada fase y antes de fusionar); en local, solo lo filtrado a lo que toques (skill `pm`, §2).

### Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado, en las capas que pide su tabla «Tests requeridos». En las pantallas, axe sin infracciones `serious` ni `critical` en tema claro y oscuro.
- Tests de arquitectura y test de estructura de la PWA en verde; build sin avisos (`TreatWarningsAsErrors`).
- Migraciones de los esquemas `settings`, `storage` (índice trigram), `ingest` (subida interactiva) e `identity` (avisos de restablecimiento) incluidas y probadas con Testcontainers.
- `docs/modules/pwa.md`, `settings.md` y las secciones de E5 de los módulos al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: las suites de E1–E4 siguen en verde (salvo los `403` → `404` de 0139, actualizados y explicados); 0173 y 0174 (intercalados), 0175 (seguridad) y 0177 (auditoría) en verde; las cifras de 0176 están en el PR y en la fila de Q56.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

### Preguntas que afectan a E5

Las decisiones del usuario de E5 (2026-11-07) ya están en los issues: Q17 (ajustes de negocio en la base de datos, ADR-0029), Q38 (mover entre Espacios), Q55 (filtrar y recortar), Q62 (aviso de restablecimiento) y Q84 (Ejecuciones que retienen cuota). Las preguntas que se abrieron al especificar E5 están **todas resueltas** (Q88 en la revisión del PR #12; el resto el 2026-11-07, PR #13):

| Pregunta | Qué hacer al implementar |
|---|---|
| ~~Q85~~ (cliente tus de la PWA), **resuelta: cambia** | `tus-js-client` detrás de `TusUploader`, con el adaptador de pwa.md §5.3 ([ADR-0030](../adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md)) (0158) |
| ~~Q86~~ (anti-blanqueo al mover), **resuelta: confirmada** | Con base `AdminAssignment` en el origen (en la decisión de `move` o en la de `delete`), solo destinos del mismo propietario actual; si no, `403 move_requires_superadmin`; la regla se repite bajo el bloqueo de las filas `Space` (0143) |
| ~~Q87~~ (`delete` en el origen al mover entre Espacios), **resuelta: cambia** | Entre Espacios se exige `move` + `delete` sobre el origen y `write` sobre el destino; dentro de un Espacio, como en E2 (0143, 0155, 0162, 0173) |
| ~~Q88~~ (tickets de descarga), **resuelta** en la revisión del PR #12 (D3) | Tickets `attachment` de un solo uso que empiezan en 60 s; `inline` de 1 h como mucho; el proxy no registra `/api/content/*` (0141, 0142, 0157) |
| ~~Q89~~ (subida más antigua que la Versión actual), **resuelta: cambia** | `CommitVersionRequest.MakeCurrent` (0145), que Ingest pone en las subidas interactivas (0147): con «nueva Versión» siempre quedan como la actual; el backup sigue la regla de E2. Sin aviso ni «Hacerla actual» en la PWA (0159) |
| ~~Q90~~ (`404` frente a `403`), **resuelta: confirmada** | Como en 0139 y 0148, en todas las rutas que reciben un `nodeId` (también `permissions/mine`, el destino de `PATCH`, `/acl` y `targetFolderId`), actualizando los tests de E2 afectados |
| ~~Q91~~ (catálogo de ajustes), **resuelta: confirmada** | El de settings.md §2, sin `Audit:RetentionDays` (D1) (0138) |
| ~~Q92~~ (disco con S3), **resuelta: confirmada** | «No disponible» hasta que S1 decida el motor (0150) |
| ~~Q93~~ (hash del cliente opcional), **resuelta: confirmada** | Como en 0146 y 0147; la PWA no calcula el hash |
| ~~Q100~~ (unidades de red en los orígenes, de E6), **resuelta: cambia E5** (2026-11-09, PR #15) | El servidor rechaza las rutas UNC de Windows al crear o editar un Job (`400 invalid_client_path` con `reason: "network_path_not_supported"`; los demás errores de formato, `reason: "invalid_format"`) y la PWA lo explica en el formulario (0148, 0169; [backup.md §14.3](../modules/backup.md#143-formato-de-las-rutas-de-los-orígenes)) |

Decisiones del usuario en la revisión del PR #12 (2026-11-07), ya en los issues: **D1** `Audit:RetentionDays` solo por configuración (0138); **D2** `path-lookup` se corta en el primer segmento sin `read` y exige `write` en las carpetas intermedias (0145); **D3** tickets cortos (0141, 0142); **D4** no se mueve nada desde otro Espacio hacia dentro de un `DeviceRoot` (0143, 0155); **D5** `write` sobre el `File` existente en todo `CommitVersion`, también en el backup (0145, 0147).

Si al implementar ves un problema, pregúntame antes de desviarte.
