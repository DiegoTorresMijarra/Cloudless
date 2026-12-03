# Prompt de arranque — Implementación local de E2 Almacenamiento

Prompt para la sesión de **implementación** de la épica E2 que el usuario lanza con Claude Code en su propia máquina (no en la nube). La especificación está en el PR de E2 ([epica-02.md](epica-02.md)), con las resoluciones posteriores de los PR #4, #6 y #8. Copia el bloque de abajo tal cual en una sesión nueva, en la raíz del repositorio, sobre una rama creada desde `master` actualizado.

---

Vamos a **implementar** la épica **E2 Almacenamiento** de Device Cloud. No uses el agente `especificador`: esta sesión escribe código de producción y tests. La especificación ya está aprobada; si algo no cuadra, se pregunta, no se reinterpreta.

## Objetivo

Implementar los issues de `issues/02-almacenamiento/` (0041–0069 y 0071; los números 0070 y 0072 no se usan, Q42) siguiendo `docs/modules/storage.md` §1–§11 (sin §2.7 ni §6.15, que son de E4). Eso incluye:
- el dominio del árbol con Espacios, Nodos y nombres normalizados, y el de Versiones, política de versionado, retención y cuotas;
- los ajustes de Storage;
- la persistencia con `NodeClosure`, Versiones, índice de Blobs, overrides y contadores de uso;
- el adaptador FileSystem de `IBlobStore` endurecido y, tras S1, el adaptador S3 de producción;
- la conexión con Identity por consultas y eventos y la **autorización provisional** detrás de `IAuthorizationService` (Q37);
- Espacios, Espacio personal y `DeviceRoot` automáticos, carpetas, listados, mover y renombrar;
- Blobs y Versiones con resolución de conflictos entre Dispositivos, cuotas, descarga con rangos, historial, restauración y borrado de Versiones anteriores, política por Espacio y por carpeta;
- trabajos de mantenimiento, retención, papelera, purga y GC con su test de propiedades;
- el spike de HEIC y las miniaturas;
- la reacción a la desactivación de usuarios, la reasignación de sus Espacios y la eliminación de un Espacio;
- la cobertura de auditoría.

E2 no tiene pantallas (el explorador es de E5). Cada issue se da por cerrado cuando sus escenarios Gherkin están cubiertos por tests automatizados en verde.

## Antes de escribir código

1. **Comprueba los prerrequisitos en el código, no en la documentación.** Al escribir este prompt (2026-11-23) ningún issue de E1 ni de E2 está implementado y ningún spike tiene resultado. Para cada fase de abajo, verifica que existen los tipos, tablas y endpoints que nombran sus issues previos de E1, por ejemplo:
   - el esquema `identity` y la tabla de historial de migraciones por módulo (0017), que 0044 reproduce para `storage`;
   - `IAuditLog` en `Audit.Contracts` (0020);
   - `CurrentPrincipal` con `SessionKind` y la política `InteractiveSession` (0022, 0023);
   - los Tokens con `ScopeNodeIds` y `ScopeActions` (0030);
   - los eventos y casos de uso de alta, roles, vinculación, revinculación y desactivación (0021, 0025, 0026, 0028, 0029, 0033), que 0048 conecta con Storage;
   - y del spike S1, el puerto `IBlobStore` en `Storage.Application`, el proyecto `tests/Contracts` con su suite y el adaptador FileSystem mínimo (0001).

   Si falta un prerrequisito, **para** y dímelo con la lista de issues que faltan: no implementes issues de E1, de spikes ni de otras épicas en esta sesión (una épica por PR).
2. Lee, en este orden:
   - `CLAUDE.md`; `docs/README.md` y `docs/roadmap.md`;
   - `docs/modules/storage.md` §1–§11 (las §12–§17 son ampliaciones de E5–E11: léelas solo para no cerrar puertas, no se implementan aquí);
   - `docs/modules/identity.md` §3.4 (`IIdentityQueries` y `CurrentPrincipal`), §5 (acciones sensibles y políticas de la API) y §7.1 (eventos que consume Storage);
   - la [arquitectura §4 y §5](../research/03-arquitectura-propuesta.md) y el [glosario](../research/01-glosario.md) (Espacio, Nodo, Versión, Blob, `DeviceRoot`, papelera);
   - ADR-0002, ADR-0003, ADR-0004, **ADR-0005**, ADR-0006, ADR-0007, ADR-0013, ADR-0017, **ADR-0021**, ADR-0022 y ADR-0031 (sustituye a ADR-0011, que cita 0054);
   - la plantilla `docs/templates/issue.md`; los issues de la fase que vayas a implementar y los de E1 de los que dependen;
   - en `docs/research/05-preguntas-resueltas.md` (resueltas; se consultan por id), Q3, Q5, Q7, Q8, Q9, Q18, Q34, Q36–Q49 y Q67.
3. **Pregunta antes de producir**: devuélveme una lista numerada de dudas (contradicciones entre documentos, huecos, decisiones que tendrías que tomar), cada una con tu propuesta por defecto, y espera mi respuesta antes de escribir código. Incluye las de la sección final.

## Prerrequisitos y orden por fases

La columna de prerrequisitos es el **cierre transitivo** de las dependencias declaradas en los issues (`depende_de`) fuera de E2, calculado con un script al escribir este prompt (cada fase añade a lo de las anteriores):

| Fase de E2 | Issues de E2 | Necesita implementado antes |
|---|---|---|
| **A. Dominio, ajustes y spike de HEIC** | 0041, 0042, 0043, 0065 | Nada fuera de E2 (solo la Fase 0). Puede adelantarse mientras se termina E1 |
| **B. Persistencia, Identity y autorización provisional** | 0044, 0045, 0048, 0049 | Lo anterior + E1: 0016–0026, 0028–0031 y 0033 (fases A–D de E1; 0027 no hace falta) |
| **C. Espacios y árbol** | 0050, 0051, 0052, 0053, 0054, 0067 | Nada nuevo |
| **D. Adaptador FileSystem** | 0046 | Lo anterior + **spike 0001** (puerto `IBlobStore`, proyecto `tests/Contracts` y FileSystem mínimo) |
| **E. Versiones, cuotas y descarga** | 0055, 0056, 0057, 0058, 0059 | Nada nuevo |
| **F. Mantenimiento, papelera y GC** | 0060, 0061, 0062, 0063, 0064 | Nada nuevo |
| **G. Eliminación y reasignación de Espacios** | 0068, 0069 | Nada nuevo |
| **H. Miniaturas y auditoría** | 0066, 0071 | Nada nuevo (0066 usa el resultado de 0065) |
| **I. Adaptador S3 de producción** | 0047 | Lo anterior + **spike 0002** (motor elegido) |

Comprobado con el mismo script: todas las dependencias declaradas existen y tienen número menor, no hay ciclos y ninguna apunta a una fase posterior. **No hay excepciones de orden.** **No hacen falta** para E2: E0 (ninguno de 0011–0015 ni 0099, aunque 0099 conviene tenerlo), E1 0027, 0032, 0034–0040, 0073, 0135 y 0448, ni los spikes S2–S5.

Lo que **E3 necesita de E2** está en [implementacion-local-e3.md](implementacion-local-e3.md): su fase A pide 0041–0045, 0048–0052 y 0054; la B, además, 0053; y la C, además, 0046, 0055–0057, 0059–0062 y 0067–0069 (no 0047, 0058 ni 0063–0066).

### Qué depende de spikes

- **S1**: **0001** para **0046** y, a través de él, todo lo de las fases E–H (0055 depende de 0046). Sin 0001 solo se pueden hacer las fases A–C. **0002** solo para **0047**: hasta entonces E2 funciona entero con el adaptador FileSystem, y `Storage:BlobStore:Provider = FileSystem` es el valor por defecto en los tests y en el despliegue mínimo. Si S1 cambia el puerto (Q46), se registra en un ADR nuevo que complemente a ADR-0005 y se ajustan 0046, 0057 y 0063: pregúntame antes.
- **0065** (spike pequeño de HEIC, dentro de E2): no depende de nada y puede ir el primero. Su resultado va a `docs/research/06-spike-heic-miniaturas.md`; 0066 incluye HEIC con Magick.NET solo si 0065 lo valida (Q41).
- **S2, S3, S4, S5**: no afectan a E2.

Orden dentro de cada fase: el de la tabla de `issues/README.md`. Puntos de orden importantes:
- 0041 → 0042 → 0043: el dominio se prueba con tablas de casos y propiedades (normalización idempotente, `NodeClosure` sin ciclos, Versión actual independiente del orden de llegada, retención que nunca devuelve la actual) antes de tocar PostgreSQL.
- 0044 fija el **protocolo de bloqueo** y el **orden global de adquisición de bloqueos** de storage.md §6.4 (el nivel 5 bis es de E4) y el reintento ante `40P01` de `IStorageUnitOfWork`. Todo lo que viene después lo usa.
- 0048 antes que 0049: la política provisional lee `IIdentityQueries`. 0049 vive en `Authorization.Application`/`Infrastructure` y usa solo `Storage.Contracts` e `Identity.Contracts`; su suite es la que 0077 (E3) tendrá que pasar.
- 0055 es el núcleo (alta de Versión con conflictos): 0056–0059 lo amplían.
- 0063 → 0064: si una propiedad del GC falla, se corrige 0063 o 0055 antes de seguir; 0066 amplía después el modelo de 0064 con las miniaturas.
- 0071 al final: recorre las mutaciones y denegaciones de toda la épica.
- **Riesgos de concurrencia pendientes de diseño** (storage.md §6.14): se resuelven al implementar el issue indicado, con un test que reproduzca el escenario de fallo: N1 en 0044, 0061 y 0062; N2 en 0052; N4 en 0068; N5 en 0062 y 0068; N7 en 0066.

**PRs**: si E1 (fases A–D) y el spike 0001 están, las fases A–H van en una rama y un PR; 0047, en su propio PR cuando haya resultado de 0002. Si no, un PR por bloque de fases, cada uno solo con issues de E2 y con su lista de issues cerrados.

## Reglas que aplican (de `CLAUDE.md`, ADR-0002, ADR-0004, ADR-0005 y ADR-0021)

- Monolito modular hexagonal: `Storage.Domain` sin EF Core ni ASP.NET Core; casos de uso y puertos en `Storage.Application`; persistencia, ajustes, publicador de eventos y miniaturas en `Storage.Infrastructure`; DTOs, fachadas (`IStorageQueries`, `IStorageIngestion`, `IBlobHoldProvider` sin implementaciones) y eventos en `Storage.Contracts`. Los DTOs REST van en `DeviceCloud.Api` (Q9). Los trabajos de mantenimiento y la cola de miniaturas, en `DeviceCloud.Jobs` con `BackgroundService` y `PeriodicTimer`, sin bibliotecas de planificación.
- Storage solo usa `Identity.Contracts`, `Audit.Contracts` y `Authorization.Contracts` de otros módulos; la autorización provisional solo usa `Storage.Contracts` e `Identity.Contracts`; los adaptadores de `IBlobStore` solo referencian Storage. Eventos en proceso tras el commit, sin outbox, con manejadores idempotentes y reconciliación (Q36).
- **CAS** (ADR-0004): los Blobs se identifican por su SHA-256 y se deduplican; mover y renombrar son solo metadatos y `NodeClosure`; nunca se tocan Blobs ni Versiones al mover. La Versión actual nunca se purga por retención (ADR-0021).
- **Autorización provisional** (storage.md §5.1, Q37): las reglas 1–7 tal cual, incluida la regla 6 del `admin` con su **riesgo aceptado** hasta E3 (acceso a los Espacios de usuarios `user` sin auditar). Una Sesión `Device` y una `OAuthClient` nunca ejercen `share`, `admin` ni `token.issue` (Q26, Q49). Los casos de uso comprueban los permisos aunque el endpoint tenga política. Denegación: `403 node_action_denied` (o `space_not_manageable` / `user_not_manageable`) y auditoría `storage.access.denied`.
- Mover entre Espacios responde `409 cross_space_move_not_supported` (Q38; lo cambia E5).
- Nombres: NFC y comparación insensible a mayúsculas, conservando el original; unicidad (`ParentId`, `NormalizedName`) entre Nodos activos.
- Auditoría por Versión (`storage.version.created`, Q43); retención y caducidad de la papelera, agregadas por pasada.
- Los tests de arquitectura (`tests/Architecture.Tests`) deben seguir en verde; añade las reglas que piden los issues.
- Vocabulario del glosario (Espacio, Nodo, Versión, Blob, `DeviceRoot`, papelera, cuota…). Nunca se llama de otra forma a un Espacio, tampoco con el término de S3 para su contenedor físico. Código, identificadores y commits en inglés; documentación en español.
- Conventional Commits (`feat:`, `test:`, `fix:`, `docs:`, `chore:`), agrupados por issue o por tema, terminando con las líneas de atribución que tengas configuradas.
- Toda decisión que tomes y no esté en la documentación va al PR en una sección «Decisiones tomadas por el agente». Si cambia un contrato, actualiza `docs/modules/storage.md` (o `identity.md` en 0048) en el mismo PR.

## Límites

- **No edites ningún ADR** (tampoco la línea de estado de ADR-0005, que pasa a `Aceptado` con el resultado de S1, no en esta sesión). Si discrepas de un ADR o de la especificación, añade una fila a la tabla de preguntas abiertas de `docs/research/04-handoff-especificador.md` (siguiente número libre) con tu propuesta por defecto, pregúntame y sigue con lo que no dependa de ella. Edita esa tabla con la herramienta de edición y comprueba después que es contigua y sin duplicados.
- No añadas dependencias NuGet, npm, herramientas ni acciones de CI que no estén aprobadas sin preguntarme. Las aprobadas para E2:
  - EF Core y Npgsql, que ya trae E1 (ADR-0006);
  - **SkiaSharp** con `SkiaSharp.NativeAssets.Linux` para JPEG, PNG y WebP (Q41, 0065, 0066);
  - **Magick.NET** solo para HEIC y solo si 0065 valida su decodificación, su licencia y el tamaño que añade a la imagen (Q41);
  - el AWS SDK for .NET (`AWSSDK.S3`) solo en `DeviceCloud.Adapters.BlobStore.S3` (ADR-0005, 0047);
  - Testcontainers para PostgreSQL y para las imágenes del motor de Blobs del compose.

  Para los tests de propiedades, **CsCheck** (aprobada por el usuario el 2026-11-23); si E1 aún no la añadió al CPM, añádela solo en los proyectos de test.
- **No anticipes cambios de épicas posteriores**: las notas de cambio de los issues de E2 dicen qué issue los aplica, y aquí se implementa lo que dicen sus escenarios:
  - `CommitVersion` sobre un `File` existente exige también `write` sobre él (D5): lo añade 0145 (E5), salvo que E5 ya esté implementado (nota de 0055);
  - `404` en lugar de `403` en lecturas sin `read` (Q90), filtrado de listados y migas (Q55), mover entre Espacios (Q38), búsqueda, tickets de descarga y ZIP: E5 (storage.md §12);
  - la API REST de Nodos y Storage cerrada a las Sesiones `Device` (`403 session_kind_not_allowed`, U1): 0217 de E6 (notas de 0049 y 0053);
  - reservas de cuota y consultas del protocolo de backup (0100–0103, E4); lecturas para la restauración (E6), casos de uso para MCP y EXIF (E8), avisos (E9), export y volcado (E10) y retenciones del GC (E11).
- No implementes la ACL, los grupos, `AdminAssignment` ni la auditoría completa (E3), ni pantallas (E5). No ejecutes los spikes 0001 ni 0002: tienen su propia sesión.

## Cómo ejecutar build y tests en local

Requisitos: .NET SDK 10 (`global.json`), Docker Engine o Docker Desktop en marcha (Testcontainers usa el socket local; no hace falta DinD).

```bash
dotnet restore DeviceCloud.slnx
dotnet build DeviceCloud.slnx -c Release --no-restore
dotnet test tests/Unit -c Release                           # dominio (nombres, árbol, Versión actual, retención, cuotas) y casos de uso con fakes
dotnet test tests/Architecture.Tests -c Release             # capas, Contracts entre módulos, autorización provisional, adaptadores de IBlobStore
dotnet test tests/Integration -c Release                    # Testcontainers: postgres:17-alpine; bloqueos, concurrencia, mantenimiento, GC y propiedades de 0064
dotnet test tests/Contracts -c Release                      # suite de IBlobStore (0001, ampliada en 0046): FileSystem; S3 contra los perfiles del compose (0047)
DC_PROPERTY_CASES=2000 dotnet test tests/Integration -c Release --filter Category=Property   # 0064 con más casos, a mano
```

- La primera ejecución de integración descarga `postgres:17-alpine`; para 0047, también las imágenes de SeaweedFS y RustFS de `deploy/docker-compose.yml`. Puedes adelantarlo con `docker pull`.
- Si usas Docker sin root o Colima/Podman, configura `DOCKER_HOST` (y `TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE` si hace falta) antes de `dotnet test`.
- El nombre de la variable que amplía los casos de 0064 lo decide 0064 («ampliable por variable de entorno»); `DC_PROPERTY_CASES` es el que ya asume E4 para 0129. Con el valor por defecto, la CI ejecuta un número acotado.
- Cada fallo de una propiedad registra su semilla y es reproducible; los tests de reloj (gracia del GC, retención, papelera) usan `TimeProvider` falso.
- El adaptador FileSystem escribe en un directorio temporal por test; no llenes el disco.
- Spike 0065: se ejecuta en un contenedor Linux como el del servidor; deja el procedimiento y la tabla en `docs/research/06-spike-heic-miniaturas.md`.
- Antes de cada push, lo mismo que la CI (`.github/workflows/ci.yml`): build, unitarios, arquitectura, integración y frontend, y además `tests/Contracts` (si la CI aún no lo ejecuta, lo añade 0001; si no lo hizo, añádelo en el PR del primer issue de E2 que lo use).

## Definición de hecho (por issue y para la épica)

- Todos los escenarios Gherkin del issue cubiertos por tests automatizados, incluidos los de error y de permiso denegado, en las capas que pide su tabla «Tests requeridos».
- Tests de arquitectura en verde; build sin avisos (`TreatWarningsAsErrors`).
- Migraciones del esquema `storage` incluidas y probadas con Testcontainers.
- `docs/modules/storage.md` al día con lo implementado (incluidas las decisiones sobre N1–N7 de §6.14); `issues/README.md` sin cambios de numeración.
- Al cerrar la épica: la suite de contrato de `IBlobStore` pasa con FileSystem (y con S3 cuando exista 0047); el test de propiedades de 0064 (ampliado por 0066) en verde; la suite de la política provisional de 0049 queda lista para que 0077 la reutilice; 0071 confirma que toda mutación y denegación de Storage se audita.
- PR hacia `master` con Resumen, Verificación (comandos y resultados), Issues cerrados, **Decisiones tomadas por el agente**, Preguntas abiertas nuevas y Siguiente paso. Integración:
  > PR hacia `master`. Si la sesión la dirige la skill `/pm`, integra el PM con su política (sin bloqueantes, CI en verde sobre el mismo commit y diff verificado). En una sesión manual, lo apruebo yo.

## Preguntas que afectan a E2

Todas las preguntas de la tabla del handoff que tocan E2 están resueltas y los issues ya recogen cada decisión. Lo que sigue son las que más pesan al implementar y los huecos detectados al escribir este prompt, cada uno con la propuesta por defecto:

| Pregunta | Qué hacer al implementar |
|---|---|
| Q36, Q37 (eventos y autorización provisional) | **Resueltas**: eventos en proceso tras el commit, sin outbox; `IAuthorizationService` definitivo con implementación provisional (0048, 0049) |
| Q39, Q40 (ADR-0021) | **Resueltas**: política por Espacio con override por carpeta heredado; la edad de retención se cuenta desde `SupersededAt` (0042, 0059, 0060) |
| Q41 (miniaturas) | **Resuelta con condición**: SkiaSharp para JPEG, PNG y WebP; Magick.NET para HEIC solo si 0065 lo valida. Propuesta por defecto: te presento el resultado de 0065 y, si lo valida, lo incorporo en 0066 sin esperar más salvo que digas lo contrario; si no, HEIC queda `Unsupported` |
| Q42 (sin borrado definitivo de usuarios) | **Resuelta**: solo se desactivan; 0067 y 0069 reaccionan y reasignan. 0070 y 0072 no existen |
| Q34, Q44 (`DeviceRoot`) | **Resueltas**: en la raíz del Espacio personal con el nombre del Dispositivo (sufijo ` (2)` si colisiona), movible dentro del Espacio; revincular no crea otro (0053, 0054) |
| Q43 (auditoría por Versión) | **Resuelta**: una entrada por Versión creada (0055, 0071) |
| Q45 (`IBlobHoldProvider`) | **Resuelta**: punto de extensión sin implementaciones en E2 (0063); la primera la añade E11 |
| Q46 (semántica del puerto) | **Resuelta con condición**: la propuesta P1/P2 de 0001 hasta que S1 concluya (0046, 0057, 0063) |
| Q47, Q48, Q67 (cuotas y eliminación) | **Resueltas**: el Espacio personal sin cuota propia, limitado por la del usuario; eliminar o reasignar el Espacio personal, solo el superadmin (0051, 0056, 0068, 0069) |
| Biblioteca de tests de propiedades | **CsCheck**, aprobada por el usuario el 2026-11-23 (ver [implementacion-local-e1.md](implementacion-local-e1.md)); E2 la usa en 0041, 0042, 0044 y 0064 |
| E2 sin S1 (hueco) | Sin 0001 solo caben las fases A–C. Propuesta por defecto: cerrar un primer PR con A–C y esperar a 0001 para el resto, sin crear el proyecto `tests/Contracts` desde E2 |
| ADR-0011 citado en 0054 (sustituido por ADR-0031) | No cambia el alcance de 0054: el `DeviceRoot` se crea al vincular, sea cual sea el agente |

Si al implementar ves un problema, pregúntame antes de desviarte.
