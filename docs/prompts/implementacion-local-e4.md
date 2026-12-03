# Prompt de arranque — Implementación local de E4 Ingesta y protocolo de backup

Prompt para la sesión de **implementación** de la épica E4 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E4 ([epica-04.md](epica-04.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E4 Ingesta y protocolo de backup** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/04-ingesta-backup/` (0100–0134) siguiendo `docs/modules/backup.md`, `docs/modules/ingest.md` y `docs/modules/protocolo-backup.md`: reserva de cuota en Storage, Jobs con pauta que ejecuta el agente, Ejecuciones, plan por lotes con cierre y reserva, Versiones de `link` con prueba de posesión, subidas tus con verificación del hash, borrados propagados y masivos, corte por Dispositivo, trabajos periódicos, límites, consultas para la PWA y los tests de propiedades, concurrencia y extremo a extremo. Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde.

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Para cada fase de abajo, verifica que existen los tipos, tablas y endpoints que nombran sus issues previos (p. ej. `IStorageIngestion` y el protocolo de reserva de Blobs de 0055, `UsageCounter` y `TryAddAsync` de 0045/0056, `IDeviceRootProvisioning` de 0054, `IAuthorizationService` definitivo de 0077/0078, `CurrentPrincipal.SessionKind` de 0022, `IIdentityQueries.GetDeviceSummaryAsync` de 0048, el proyecto `tests/Contracts` de 0001). Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de E1, E2 ni E3 en esta sesión (una épica por PR).
2. **Lectura del PM (una vez, al planificar la épica).** Lee, en este orden: `CLAUDE.md`; de `docs/README.md`, solo «Notas sobre ADR aceptados»; de `docs/roadmap.md`, solo lo que afecta a E4: sus filas en «Estado» y en «Dependencias entre épicas», los párrafos de «Estado» que la nombran y las filas de «Qué spike bloquea qué» que la citan; `docs/modules/backup.md`, `ingest.md` y `protocolo-backup.md` enteros; `docs/modules/storage.md` §2.6, §2.7, §3.3, §6.4, §6.5, §6.9 y §6.15; `docs/modules/authorization.md` §3.3 y §5.1; `docs/modules/identity.md` §3.4, §6.5, §6.6 y §7; ADR-0002, ADR-0004, ADR-0005, ADR-0006, ADR-0007, ADR-0012, ADR-0013, ADR-0017, ADR-0023, ADR-0025 y ADR-0026; la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar y los de E1–E3 de los que dependen; las preguntas abiertas de `docs/research/04-handoff-especificador.md` y, por id, las resueltas de `docs/research/05-preguntas-resueltas.md` (Q71–Q82, resueltas el 2026-11-06, y las abiertas desde Q83). Los workers y los revisores no hacen esta lectura: leen solo lo de [«Lectura del worker y del revisor (por issue)»](#lectura-del-worker-y-del-revisor-por-issue).
3. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

### Lectura del worker y del revisor (por issue)

Los workers y los revisores no repiten la lectura del PM. Cada uno lee solo esto, y por partes:
- el issue o los issues que le encarga el PM;
- las secciones de `docs/modules/` que el issue enlaza o cita por §, más las que el PM liste en el encargo: localízalas con `grep -n '^#' docs/modules/<módulo>.md` y léelas con `offset`/`limit`, nunca el fichero entero;
- **lectura entera para el worker**: `docs/modules/protocolo-backup.md`, el contrato de la épica (todos sus issues lo usan como interfaz);
- solo los ADR de la cabecera `adrs:` del issue;
- las preguntas que cite el issue, buscadas por id (`grep -n '### Q45' docs/research/05-preguntas-resueltas.md`) y leídas con `offset`/`limit`; si una no está ahí, sigue abierta: pregunta al PM;
- la sección [«Reglas de la épica»](#reglas-de-la-épica) de este prompt y las líneas del resto del prompt que nombran su issue (`grep -n '<número>' docs/prompts/implementacion-local-e4.md`).

No leen `docs/README.md`, `docs/roadmap.md`, el handoff ni documentos de módulo enteros, salvo `protocolo-backup.md`.

## Prerrequisitos y orden por fases

Lo mínimo que tiene que existir ya, además del esqueleto de la Fase 0 (solución, tests de arquitectura, CI, compose). La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues, calculado con un script al especificar E4 (cada fase añade a lo de las anteriores):

| Fase de E4 | Issues de E4 | Necesita implementado antes |
|---|---|---|
| **A. Fundaciones y ampliación de Storage** | 0100–0108 | Spike 0001 (proyecto `tests/Contracts`). E1: 0016–0026, 0028–0031 y 0033. E2: 0041–0046, 0048–0056, 0059–0062 y 0068 |
| **B. Jobs, Ejecuciones y plan** | 0109–0114 | Lo anterior + E3: 0074–0078 (ACL definitiva y límites de Dispositivos) |
| **C. Subidas y cierre de la Ejecución** | 0115–0119 | Lo anterior + spike 0005 (servidor tus de pruebas y versión de `tusdotnet`) |
| **D. Borrados, corte por Dispositivo, trabajos periódicos, límites y consultas** | 0120–0127 | Lo anterior + E3: 0079 (`IAdministrationScope`, para la lectura de admins gestores en 0127) |
| **E. Verificación** | 0128–0131, 0133 y 0134 | Lo anterior + E2: 0057, 0058, 0063 y 0064 (GC y su test de propiedades, que 0129 extiende) + E3: 0089 y 0090 (auditoría agregada y su consulta) |
| **F. Revisión con S3** | 0132 | Lo anterior + spike 0006 (medición en Android real, la ejecutas tú) |

Ningún issue depende de otro de una fase posterior y todas las dependencias tienen número menor (comprobado con el mismo script). **No hacen falta** para E4: los spikes S2, S4 y S5 (0003, 0004, 0007–0010), E0 0011 y 0013–0015, 0002 y 0047 (motor S3 de producción: E4 funciona con el adaptador FileSystem), 0012 (salvo para añadir el volumen de staging al compose, ver 0105), 0027, 0032, 0034–0040, 0065–0067, 0069, 0071, 0073, 0080–0088, 0091–0099 y 0135 (forzar `RelinkRequired`, E1).

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- 0100 → 0101 → 0102: la reserva de cuota es un cambio del núcleo de Storage. Antes de seguir, la suite de 0055–0058 y la de 0064 tienen que pasar sin cambios (la regla de admisión nueva solo añade `ReservedBytes`).
- 0103 antes que 0109 y 0112: `ValidateName`, `GetCurrentFilesAsync` e `IsBlobLinkableAsync` son la base de la validación y la clasificación.
- 0111 crea `RunTerminator` (cancelar subidas, liberar la reserva, evento y auditoría); todos los caminos que terminan una Ejecución lo reutilizan.
- 0115 crea el **cliente tus de pruebas**, que usan 0116–0118, 0124, 0131 y 0134.
- 0129, 0130, 0133 y 0134 son de tests: hazlos en cuanto estén sus dependencias, no al final de todo. Si una propiedad o un intercalado falla, se corrige el issue que lo implementa.
- 0132 no bloquea nada: los límites son configurables.

**PRs**: si E1–E3 están completos, toda E4 (salvo 0132) va en una rama y un PR. Si no, un PR por fase, cada uno solo con issues de E4 y con su lista de issues cerrados. 0132, en su propio PR cuando tengas el resultado de 0006.

## Reglas de la épica

Lectura obligatoria del worker y del revisor: todas las secciones que siguen, hasta el final del prompt.

### Reglas que aplican (de `CLAUDE.md` y ADR-0002)

- Monolito modular hexagonal: por módulo `Domain`, `Application` (casos de uso y puertos), `Infrastructure` y `Contracts`. El dominio no referencia infraestructura ni frameworks web. Los adaptadores de entrada (`DeviceCloud.Api`, `DeviceCloud.Upload`, `DeviceCloud.Jobs`) solo llaman a casos de uso.
- Los módulos se comunican solo por `Contracts` (fachadas, DTOs y eventos) o eventos en proceso tras el commit (Q36). Backup referencia los `Contracts` de Identity, Authorization, Storage, Ingest y Audit. **Ingest nunca referencia `Backup.Contracts`**: no conoce los Jobs. Ninguno lee ni bloquea tablas de otro esquema.
- **Sin transacciones entre módulos**: Backup e Ingest nunca mantienen abierta una transacción de su esquema mientras llaman a otra fachada (backup.md §6.14, ingest.md §6.6). Cada paso es idempotente.
- En Storage, el **orden global de bloqueos** de storage.md §6.4, con el nivel 5 bis de la reserva después de los contadores.
- `Shared/DeviceCloud.Contracts` solo contiene los DTOs del protocolo (Q9), sin referencias a código de servidor. Los DTOs de la PWA van en `DeviceCloud.Api`.
- Los tests de arquitectura (`tests/Architecture.Tests`) deben seguir en verde; añade las reglas que piden 0106, 0107 y 0108.
- Vocabulario del glosario (Espacio, Nodo, Versión, Blob, Job, Ejecución, Origen, Plan, Reserva de cuota, Subida, Dispositivo…). Código, identificadores y commits en inglés; documentación en español.
- Conventional Commits (`feat:`, `test:`, `fix:`, `docs:`, `chore:`), agrupados por issue o por tema, terminando con las líneas de atribución que tengas configuradas.
- Toda decisión que tomes y no esté en la documentación va al PR en una sección «Decisiones tomadas por el agente». Si cambia un contrato, actualiza el documento del módulo afectado en el mismo PR.

### Límites

- **No edites ningún ADR.** Si discrepas de un ADR o de la especificación, añade una fila a la tabla de preguntas abiertas de `docs/research/04-handoff-especificador.md` (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella.
- No cambies el stack ni añadas dependencias NuGet o npm que no estén en los ADRs o en las preguntas resueltas sin preguntarme antes. `tusdotnet` es la biblioteca de ADR-0012 y del spike 0005 (usa la versión que fijó 0005). El limitador de peticiones es el de ASP.NET Core. El cron simple y el cliente tus de pruebas se escriben sin bibliotecas. Para los tests de propiedades, **CsCheck** (aprobada por el usuario el 2026-11-23, la de 0064).
- No implementes `IDeviceReachContributor`: E4 decidió que no hace falta (backup.md §2.2).
- No implementes `DeviceCloud.Client` ni nada de los agentes (E6, E7), ni pantallas (E5).

### Cómo ejecutar build y tests en local

Requisitos: .NET SDK 10 (`global.json`), Docker Engine o Docker Desktop en marcha (Testcontainers lo usa por el socket local; no hace falta DinD).

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release
dotnet test tests/Architecture.Tests -c Release
dotnet test tests/Integration -c Release                     # Testcontainers: postgres:17-alpine (los de rendimiento y volumen se omiten)
dotnet test tests/Contracts -c Release                       # IBlobStore (0001), IUploadStagingStore (0105), protocolo tus (0115)
DC_RUN_PERFORMANCE=1 dotnet test tests/Integration -c Release --filter Category=Performance   # medición de 0128, solo a mano
DC_PROPERTY_CASES=2000 dotnet test tests/Integration -c Release --filter Category=Property    # 0129 con más casos, a mano
```

- La primera ejecución de integración descarga `postgres:17-alpine`; puedes adelantarlo con `docker pull postgres:17-alpine`.
- Si usas Docker sin root o Colima/Podman, configura `DOCKER_HOST` (y `TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE` si hace falta) antes de `dotnet test`.
- Los tests de staging usan un directorio temporal por test; el de `staging_full` usa un `IUploadStagingStore` de pruebas que informa de poco espacio libre (no llenes el disco).
- Antes de cada push, lo mismo que la CI (`.github/workflows/ci.yml`): build, unitarios, arquitectura, integración y frontend, y además `tests/Contracts` (si la CI aún no lo ejecuta, añádelo en el PR del primer issue que lo use).

### Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado, en las capas que pide su tabla «Tests requeridos».
- Tests de arquitectura en verde; build sin avisos (`TreatWarningsAsErrors`).
- Migraciones de los esquemas `backup` e `ingest` (y la de `storage` de 0100) incluidas y probadas con Testcontainers.
- `docs/modules/backup.md`, `ingest.md`, `protocolo-backup.md` y `storage.md` al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: las suites de 0055–0058 y 0064 siguen en verde con la reserva de cuota; 0129 (propiedades de la reserva), 0130 (intercalados del plan), 0134 (intercalados de subidas y finalización, con I1–I8) y 0133 (seguridad y abuso, C10–C12) en verde; 0131 recorre el protocolo de extremo a extremo; las cifras de volumen de auditoría de 0128 están en el PR.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

### Preguntas resueltas que afectan a E4

Resueltas el 2026-11-06 (PR #10). Los issues ya recogen cada decisión:

| Pregunta | Qué hacer al implementar |
|---|---|
| ~~Q71~~ (`link` con prueba de posesión, [ADR-0026](../adr/0026-link-solo-con-prueba-de-posesion.md)) | `link` solo si el usuario del Dispositivo ya tiene una Versión con ese Blob; si no, `upload` (0103, 0112) |
| ~~Q72~~ (reutilizar el `DeviceRoot` fuera de la carpeta elegida), ~~Q73~~ (`write` además de `backup.manage`), ~~Q74~~ (solo el propietario gestiona; superadmin y admins gestores leen) | Como está en 0109, 0121 y 0127 |
| ~~Q75~~ (borrado masivo, **cambia**) | Más de 100 borrados, o más del 20 % de un origen con **al menos 50** ficheros; si se supera, todos los borrados de la Ejecución quedan pendientes. Tercer ajuste `MassDeletionMinSourceFiles` (0104, 0121) |
| ~~Q76~~ (600 por minuto para tus y `/api/uploads/*`, sin contar los `PATCH`), ~~Q77~~ (8 subidas abiertas y 20 GiB de staging por Dispositivo), ~~Q79~~ (metadatos tus obligatorios) | Como está en 0115 y 0126; configurables y las cifras se revisan con S3 (0132) |
| ~~Q78~~ (cuándo `CompletedWithErrors` limpia el atraso) | Como está en 0119 y 0125 |
| ~~Q80~~ (la parte reservada se respeta aunque baje la cuota) | Como está en 0101; la comprueba la propiedad 2 de 0129 |
| ~~Q81~~ (arquitectura §5.5b) | Ya describe el plan con reserva y el `507` previo; no cambia la implementación |
| ~~Q82~~ (actividad y `MaxRunDuration`; cancelación por el superadmin) | Solo el progreso cuenta y `MaxRunDuration` = 7 días (0123). **Nuevo**: el `superadmin` en Sesión `Pwa` cancela cualquier Ejecución (`cancelled_by_superadmin`, auditoría `backup.run.cancelled_by_superadmin`, 0127); el propietario del Espacio no |
| ~~Q70~~ (superadmin solo en `Pwa`, [ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)) | Afecta a 0109: la autorización con la semántica del Dispositivo tampoco usa la base `Superadmin` (la aplica 0078, prerrequisito de la fase B) |
| ~~Q69~~ (forzar `RelinkRequired`) | Afecta a E4 de forma indirecta: un Dispositivo forzado a `relink_required` se trata como cualquier otro (0122), y tras revincular, 0122 pasa a `Failed` (`device_relink_required`) las Ejecuciones activas anteriores a la revinculación (`StartedAt < RelinkedAt`, `GetDeviceSummaryAsync`); el resto de E4 no cambia |

Las preguntas que tocan E4 están resueltas hasta la Q84; las que se abran después estarán en la tabla del handoff. Si al implementar ves un problema, pregúntame antes de desviarte.
