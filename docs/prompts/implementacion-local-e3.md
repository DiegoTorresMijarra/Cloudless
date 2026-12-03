# Prompt de arranque — Implementación local de E3 Autorización

Prompt para la sesión de **implementación** de la épica E3 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E3 ([epica-03.md](epica-03.md)). Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E3 Autorización** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/03-autorizacion/` (0074–0098) siguiendo `docs/modules/authorization.md`: ACL heredable con usuarios y grupos, marca «sin herencia», asignaciones de admin, sustitución de la política provisional de `IAuthorizationService` (issue 0049) **sin tocar a sus llamantes**, límites de Tokens, Dispositivos y clientes OAuth, `share` limitado, explicación de permisos, auditoría ampliada (agregación, retención y consulta) y las pantallas de grupos y asignaciones. Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde.

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Hoy (al especificar E3) ningún issue de E1 ni de E2 está implementado. Para cada fase de abajo, verifica que existen los tipos, tablas y endpoints que nombran sus issues previos (p. ej. `NodeClosure` y `IStorageQueries` de 0044 y 0049, `CurrentPrincipal.SessionKind` de 0022, `IIdentityQueries` de 0048). Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de E1 ni de E2 en esta sesión (una épica por PR).
2. **Lectura del PM (una vez, al planificar la épica).** Lee, en este orden: `CLAUDE.md`; de `docs/README.md`, solo «Notas sobre ADR aceptados»; de `docs/roadmap.md`, solo lo que afecta a E3: sus filas en «Estado» y en «Dependencias entre épicas», los párrafos de «Estado» que la nombran y las filas de «Qué spike bloquea qué» que la citan; `docs/modules/authorization.md` entero; `docs/modules/storage.md` §3.3, §3.4, §5.1, §6.4 y §7; `docs/modules/identity.md` §2.3, §3.3, §3.4, §5 y §7; ADR-0002, ADR-0006, ADR-0007, ADR-0008, ADR-0009 y ADR-0017; la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar y los issues de E1/E2 de los que dependen; las preguntas abiertas de `docs/research/04-handoff-especificador.md` y, por id, las resueltas de `docs/research/05-preguntas-resueltas.md`. Los workers y los revisores no hacen esta lectura: leen solo lo de [«Lectura del worker y del revisor (por issue)»](#lectura-del-worker-y-del-revisor-por-issue).
3. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código.

### Lectura del worker y del revisor (por issue)

Los workers y los revisores no repiten la lectura del PM. Cada uno lee solo esto, y por partes:
- el issue o los issues que le encarga el PM;
- las secciones de `docs/modules/` que el issue enlaza o cita por §, más las que el PM liste en el encargo: localízalas con `grep -n '^#' docs/modules/<módulo>.md` y léelas con `offset`/`limit`, nunca el fichero entero;
- solo los ADR de la cabecera `adrs:` del issue;
- las preguntas que cite el issue, buscadas por id (`grep -n '### Q45' docs/research/05-preguntas-resueltas.md`) y leídas con `offset`/`limit`; si una no está ahí, sigue abierta: pregunta al PM;
- la sección [«Reglas de la épica»](#reglas-de-la-épica) de este prompt y las líneas del resto del prompt que nombran su issue (`grep -n '<número>' docs/prompts/implementacion-local-e3.md`).

No leen `docs/README.md`, `docs/roadmap.md`, el handoff ni documentos de módulo enteros.

## Prerrequisitos y orden por fases

Lo mínimo que tiene que existir ya, además del esqueleto de la Fase 0 (solución, tests de arquitectura, CI, compose):

| Fase de E3 | Issues de E3 | Necesita implementado antes |
|---|---|---|
| **A. Núcleo** | 0074, 0075, 0076, 0077, 0078, 0079, 0080, 0083, 0084, 0087, 0088, 0089 | E1: 0016–0031 y 0033. E2: 0041–0045, 0048–0052 y 0054 (árbol, `NodeClosure`, `IStorageQueries`, Espacio personal, `DeviceRoot` y la política provisional de 0049) |
| **B. Herencia, explicación y concurrencia de la ACL** | 0085, 0086, 0097 | Lo anterior + E2 0053 (mover y renombrar) |
| **C. Administración global, auditoría, contrato, rendimiento y cierre** | 0081, 0082, 0090, 0091, 0092, 0093, 0094, 0096, 0098 | Lo anterior + E2 0046, 0055–0057, 0059–0062 y 0067–0069, y el spike 0001 (crea el proyecto `tests/Contracts`, donde vive la suite de 0092, a la que 0094 añade el caso de `AuthorizeManyAsync`, además de la suite de `IBlobStore` y el adaptador FileSystem). No hacen falta 0047, 0058 ni 0063–0066 |
| **D. Pantallas** | 0095 | Lo anterior + E0 0012 y 0014 y la PWA de E1 (0035, 0036) |

Los cierres transitivos de estas fases están comprobados con un script tras la segunda revisión del PR #5: ningún issue depende de otro de una fase posterior y todas las dependencias tienen número menor (p. ej. 0094 depende de 0086 y de 0092 y por eso va en la fase C, después de 0092).

Orden dentro de cada fase: el de la tabla de `issues/README.md` (respeta las dependencias declaradas en cada issue). Puntos de orden importantes:
- 0074 → 0075 → 0076 → 0077: el dominio y el evaluador se prueban con tablas de verdad antes de tocar PostgreSQL; 0077 sustituye la implementación de 0049 y debe pasar su suite de tests (salvo la regla 6 provisional y la base `Superadmin` de los Tokens, Sesiones `OAuthClient` y Dispositivos del superadmin, Q70, que cambian a propósito).
- 0079 antes que 0080, 0081 y 0083: `IAdministrationScope` es la base del alcance del admin.
- 0089 antes que 0090, 0096 y 0098: las columnas y la agregación de auditoría.
- 0084 antes que 0097 (concurrencia de la edición de la ACL), y 0097 antes de dar por buena la API de ACL.
- 0092, 0093 y 0094 son de tests: hazlos en cuanto estén sus dependencias, no al final de todo. 0094 va después de 0092 porque añade su caso a la suite de contrato.

**PRs**: si E1 y E2 están completos, toda E3 va en una rama y un PR. Si no, un PR por fase (A, B, C, D), cada uno solo con issues de E3 y con su lista de issues cerrados.

## Reglas de la épica

Lectura obligatoria del worker y del revisor: todas las secciones que siguen, hasta el final del prompt.

### Reglas que aplican (de `CLAUDE.md` y ADR-0002)

- Monolito modular hexagonal: por módulo `Domain`, `Application` (casos de uso y puertos), `Infrastructure` y `Contracts`. El dominio no referencia infraestructura ni frameworks web. Los adaptadores de entrada (`DeviceCloud.Api`, `DeviceCloud.Jobs`) solo llaman a casos de uso.
- Los módulos se comunican solo por `Contracts` (fachadas, DTOs y eventos) o eventos en proceso tras el commit (Q36). Authorization referencia solo `Identity.Contracts`, `Storage.Contracts` y `Audit.Contracts`; Identity y Storage, solo `Authorization.Contracts`. Authorization **nunca** lee ni bloquea tablas de los esquemas `storage` ni `identity`.
- Los tests de arquitectura (`tests/Architecture.Tests`) deben seguir en verde; añade las reglas nuevas que piden los issues (p. ej. sin ciclos de DI en 0092).
- Vocabulario del glosario (Espacio, Nodo, Versión, Blob, Dispositivo, Token, Sesión…). Código, identificadores y commits en inglés; documentación en español.
- Conventional Commits (`feat:`, `test:`, `fix:`, `docs:`, `chore:`), agrupados por issue o por tema, terminando con las líneas de atribución que tengas configuradas.
- Toda decisión que tomes y no esté en la documentación va al PR en una sección «Decisiones tomadas por el agente». Si cambia un contrato, actualiza `docs/modules/authorization.md` (o el documento del módulo afectado) en el mismo PR.

### Límites

- **No edites ningún ADR.** Si discrepas de un ADR o de la especificación, añade una fila a la tabla de preguntas abiertas de `docs/research/04-handoff-especificador.md` (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella.
- No cambies el stack ni añadas dependencias NuGet o npm que no estén en los ADRs o en las preguntas resueltas sin preguntarme antes. Para los tests de propiedades usa **CsCheck** (aprobada por el usuario el 2026-11-23; la añadió E1 al CPM); si por algún motivo aún no está, añádela solo en los proyectos de test, sin preguntar.
- No implementes issues de otras épicas. No añadas caché global de permisos (solo si 0094 lo justifica y yo lo apruebo, Q56).
- No toques los llamantes de `IAuthorizationService` en Storage ni en Identity salvo lo que indican 0080, 0081, 0082 y 0088.

### Cómo ejecutar build y tests en local

Requisitos: .NET SDK 10 (`global.json`), Node 22 con npm, Docker Engine o Docker Desktop en marcha (Testcontainers lo usa por el socket local; no hace falta DinD).

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release
dotnet test tests/Architecture.Tests -c Release
dotnet test tests/Integration -c Release                     # Testcontainers: postgres:17-alpine (los de rendimiento se omiten)
dotnet test tests/Contracts -c Release                       # suites de contrato (IBlobStore de 0001, IAuthorizationService de 0092)
DC_RUN_PERFORMANCE=1 dotnet test tests/Integration -c Release --filter Category=Performance   # 0094, solo a mano
```

- La primera ejecución de integración descarga `postgres:17-alpine`; puedes adelantarlo con `docker pull postgres:17-alpine`.
- Si usas Docker sin root o Colima/Podman, configura `DOCKER_HOST` (y `TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE` si hace falta) antes de `dotnet test`.
- Para probar a mano contra una base persistente: `cd deploy && cp .env.example .env` (cambia los valores) y `docker compose up -d` (solo PostgreSQL). Ver `deploy/README.md`.
- PWA (fase D): `cd src/Web/devicecloud-pwa && npm ci && npx ng build && npx ng test --no-watch`; los E2E con Playwright usan la base de 0014.
- Antes de cada push, lo mismo que la CI (`.github/workflows/ci.yml`): build, unitarios, arquitectura, integración y frontend, y además `tests/Contracts` (la CI actual no lo ejecuta todavía; si 0001 o 0092 lo añaden a `ci.yml`, se hace en su PR).
- Los tests de rendimiento de 0094 deben omitirse sin `DC_RUN_PERFORMANCE=1`: la CI ejecuta `tests/Integration` sin filtro.

### Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado, en las capas que pide su tabla «Tests requeridos».
- Tests de arquitectura en verde; build sin avisos (`TreatWarningsAsErrors`).
- Migraciones del esquema `authorization` (y de `audit`, en 0089) incluidas y probadas con Testcontainers.
- `docs/modules/authorization.md` (y `storage.md` / `identity.md` si cambia algo suyo) al día con lo implementado; `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: la suite de 0049 pasa contra la implementación nueva (salvo la regla 6), las tablas de verdad A–D de authorization.md §5.2 están cubiertas por 0075 y 0092, y 0096 confirma que el riesgo aceptado de E2 (Q37) está cerrado.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Sin merge: lo apruebo yo.

### Preguntas resueltas tras especificar E3

| Pregunta | Qué hacer al implementar |
|---|---|
| ~~Q49~~ **Resuelta** (Sesión `Device` sin acciones sensibles) | Regla firme: una Sesión `Device` no ejerce `share`, `admin` ni `token.issue`, tampoco en su `DeviceRoot` (0078; ya la aplica la política provisional de 0049). No hace falta aislarla para poder quitarla |
| ~~Q34~~ y ~~Q44~~ **Resueltas** (revincular reutiliza el mismo `Device`; `DeviceRoot` en la raíz del Espacio personal, movible dentro del Espacio) | No cambian E3: el `DeviceId` se conserva al revincular, así que el alcance del Dispositivo (0078) sigue saliendo del mismo `DeviceRoot`, esté donde esté. 0029 y 0054 ya están entre los prerrequisitos de la fase A |
| ~~Q43~~ **Resuelta** (auditoría por Versión) | `storage.version.created` sigue siendo una entrada por Versión y no entra en la lista de acciones agregadas de 0089; no añadas resumen por Ejecución (E4, solo si las mediciones lo exigen) |
| ~~Q50~~–~~Q63~~ **Resueltas** (PR #8; reglas de modelo en [ADR-0023](../adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)) | Implementar lo especificado en los issues, que ya recogen las decisiones: propietario y admin asignado inmunes a `deny` (Q50); ACE solo de usuario o grupo (Q51); asignación automática al crear usuarios o Espacios (Q52, 0080, 0081); mantener la regla de E2 al mover (Q54); no filtrar listados (Q55, lo decide E5); solo caché por petición, anotando las mediciones de 0094 en la fila de Q56; alcance del admin en la auditoría (Q57, 0090); sin ACE automática y sin que un admin se nombre propietario (Q58, 0081, 0082); directorio de principales (Q59, 0087); excepción del propietario a `ace_affects_self` (Q60, 0084); `cannot_add_self` para todos (Q61, 0083); filtro `targetCreatedBy` (Q62, 0090); `share` limitado al restablecer la herencia (Q63, 0085) |
| ~~Q53~~ **Resuelta, cambia E3** (PR #8) | **La asignación de un usuario a un admin sí da acceso a sus Espacios**, de forma dinámica: el paso 6 de authorization.md §5.1 y `CanAdministerSpaceAsync` cuentan también los Espacios cuyo propietario actual es un usuario asignado (con rol `user`), incluidos el personal y sus `DeviceRoot`. Lo aplican 0075, 0077, 0079 (añade `IStorageQueries.ListSpaceIdsOwnedByAsync`), 0081, 0082 y 0090. Sin filas nuevas ni limpieza al retirar la asignación. Correcciones de la revisión del PR #8: la base `AdminAssignment` solo vale en Sesión `Pwa` (0077, 0078); un admin no cambia el propietario ni reasigna hacia un usuario que tiene asignado (`403 owner_change_requires_superadmin`, 0081, 0082); `DELETE` de una asignación de Espacio alcanzable por su propietario → `409 space_reachable_via_user` (0079); escrituras condicionales sobre el propietario (`409 space_owner_changed`); `via` en la clave de agregación (0089) |
| ~~Q67~~ y ~~Q68~~ **Resueltas** (PR #8) | Eliminar o reasignar el Espacio personal lo hace solo el superadmin (0068, 0069, 0081). Nadie se quita a sí mismo de un grupo: `403 cannot_remove_self` (0083) |
| ~~Q8~~, ~~Q9~~, ~~Q13~~, ~~Q17~~ **Resueltas** (PR #8) | `Contracts` de módulo con DTOs de casos de uso, fachadas y eventos; los DTOs REST de E3 siguen en `DeviceCloud.Api` (en `Shared/DeviceCloud.Contracts` solo va el protocolo de backup que consumen los clientes .NET, de E4); ajustes por configuración. Las reglas de paquetes por capa (Q13) llegan con el issue 0099 (E0), que no es prerrequisito de E3 |
| ~~Q69~~ **Resuelta** (2026-11-06, PR #10: el propietario fuerza `RelinkRequired` desde la PWA) | No afecta a E3; es de E1 (issue nuevo 0135) |
| ~~Q70~~ **Resuelta** (2026-11-06, PR #10; [ADR-0025](../adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)) | **El superadmin también pierde su base fuera de `Pwa`**: el paso 4 de authorization.md §5.1 solo se aplica a una Sesión `Pwa` del superadmin; sus Tokens, Sesiones `OAuthClient` y Dispositivos se evalúan con la propiedad, la ACL y sus scopes, sin auditar `storage.superadmin.access`. Lo aplican 0075 (tabla de verdad, oráculo y propiedades), 0077, 0078 y 0092 |

### Preguntas abiertas que siguen vivas y afectan a E3

| Pregunta | Qué hacer al implementar |
|---|---|
| Q25 y Q26 (parte de E8), Q38 (se especifica en E5) | No afectan a la implementación de E3 más allá de lo especificado |

Si al implementar una de estas propuestas ves un problema, pregúntame antes de desviarte.
