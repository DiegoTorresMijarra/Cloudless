# ADR-0032: Restauración desde el agente limitada a los `DeviceRoot` del propio Dispositivo

- Estado: Aceptado
- Fecha: 2026-11-09
- Complementa a [ADR-0013](0013-motor-backup-incremental.md) y a [ADR-0031](0031-agente-pc-como-proceso-del-usuario.md) (no los sustituye ni cambia su decisión)

## Contexto y problema
Hasta E5, restaurar era cosa de la PWA: el explorador descarga una Versión con un ticket de descarga ligado a una Sesión `Pwa` ([storage.md §12.4](../modules/storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)). El usuario decidió en la entrevista de E6 (2026-11-09) que el agente PC restaure por CLI (`restore`), **solo desde los `DeviceRoot` de ese Dispositivo** y de cualquier Versión, para que una credencial de Dispositivo robada no dé acceso al resto de Espacios del usuario. Restaurar no sobrescribe por defecto.

La autorización actual ya limita a una Sesión `Device` al subárbol de sus `DeviceRoot` (más las raíces de `IDeviceReachContributor`, que no tiene implementaciones) y la evalúa como su usuario sin acciones sensibles ([authorization.md §5.1](../modules/authorization.md#51-pasos), paso 3.3; [ADR-0023](0023-precisiones-de-e3-al-modelo-de-autorizacion.md)). Pero los DTOs de la API REST de Storage viven en `DeviceCloud.Api` (Q9) y su contrato cambia con las épicas (Q90 cambió `403` por `404`), y el agente solo debe depender del protocolo versionado de `Shared/DeviceCloud.Contracts`. Además, el límite «solo sus `DeviceRoot`» dependería de que nadie implemente nunca `IDeviceReachContributor`.

## Opciones consideradas
- **A.** El agente usa la API REST de Storage (`/api/nodes/*`) con su Sesión `Device`.
- **B. Endpoints de restauración en el protocolo del agente** (`/api/backup/device/restore/*`), con DTOs versionados en `Shared/DeviceCloud.Contracts`, que comprueban de forma explícita que cada Nodo está bajo un `DeviceRoot` del Dispositivo y que después autorizan `read` o `history` con el principal del Dispositivo.
- **C.** Tickets de descarga también para las Sesiones `Device`.

## Decisión
**Opción B.**
- El Dispositivo lista sus `DeviceRoot`, recorre su contenido, consulta las Versiones de un `File` y descarga el contenido de una Versión por endpoints propios bajo `/api/backup/device/restore/` (Sesión `Device`, cabecera `DeviceCloud-Protocol`), que forman parte de la versión 1 del protocolo como ampliación aditiva ([protocolo-backup.md §8](../modules/protocolo-backup.md#8-ampliaciones-de-e6)).
- Cada petición comprueba, **antes** de autorizar, que el Nodo o la Versión está bajo un `DeviceRoot` **activo del propio Dispositivo** (no basta el alcance del Dispositivo en Authorization); si no, `404` sin revelar que existe. Después Storage autoriza `read` (Versión actual) o `history` (anteriores) con el principal del Dispositivo, con la regla del `404` ([Q90](../research/04-handoff-especificador.md#preguntas-abiertas)).
- **Solo lectura**: la restauración nunca cambia nada en el servidor (no restaura Versiones ni saca Nodos de la papelera). Por defecto lista y descarga Nodos activos; con `restore --include-trash` también lista y descarga, **en solo lectura**, lo que está en la papelera dentro de sus `DeviceRoot`, sin sacarlo de ella (decisión del usuario U2, 2026-11-09, revisión del PR #14; resuelve [Q103](../research/04-handoff-especificador.md#preguntas-abiertas)).
- El contenido se descarga con la cabecera `Authorization` (un cliente .NET la puede enviar); los tickets de descarga siguen siendo solo de la PWA.
- **La API REST de Nodos y Storage se cierra a las Sesiones `Device`** (decisión del usuario U1, 2026-11-09, revisión del PR #14): `/api/nodes/*`, `/api/spaces/*`, `/api/trash/*` y el resto de rutas de Storage y las de Authorization sobre Nodos responden `403 session_kind_not_allowed` a una Sesión `Device`, antes de resolver el Nodo. Un Dispositivo solo puede usar el protocolo de backup (E4) y el de restauración (E6), más la desvinculación y el catálogo de versiones del agente ([authorization.md §15](../modules/authorization.md#15-ampliaciones-de-e6), [storage.md §13](../modules/storage.md#13-ampliaciones-de-e6)). Las fachadas que Backup e Ingest llaman con el principal del Dispositivo no cambian.
- En el equipo: no sobrescribe por defecto (carpeta nueva o salta lo que existe); `--overwrite` explícito mueve el fichero reemplazado a la papelera del sistema si es posible; los nombres se sanean y ninguna escritura sale de la carpeta destino ([agente-pc.md §9](../modules/agente-pc.md#9-restauración)).

## Consecuencias
- Positivas:
  - Con U1, lo que garantiza este ADR es esto: una credencial de Dispositivo robada solo permite **subir backups por el protocolo** de E4 (que escribe y, con `propagate`, envía a la papelera dentro de sus `DeviceRoot`, con el umbral de borrado masivo) y **leer** el contenido de sus `DeviceRoot`, también lo que está en su papelera. No lee, mueve, renombra, borra ni restaura nada por la API REST de Nodos, ni alcanza el resto de Espacios del usuario.
  - El límite de la lectura no depende de que `IDeviceReachContributor` siga vacío: lo comprueban los endpoints de restauración.
  - El agente depende solo del protocolo versionado.
- Negativas:
  - Endpoints y DTOs nuevos que mantener, con su límite de peticiones y su auditoría.
  - Cambia contratos de E2 y E3: los escenarios en los que una Sesión `Device` usaba `/api/nodes/*` pasan a recibir `403 session_kind_not_allowed` (notas de cambio en 0049, 0053, 0086 y 0139; lo implementa 0217).
  - El agente no restaura lo que otro Dispositivo o la PWA subió fuera de sus `DeviceRoot`; para eso está la PWA.
  - No es una garantía frente a quien controla el equipo como `root` o administrador: puede leer la credencial (riesgo aceptado, [agente-pc.md §14](../modules/agente-pc.md#14-seguridad)); con U1 esa credencial ya solo da lo descrito arriba.
- Implementación: [backup.md §15](../modules/backup.md#15-ampliaciones-de-e6), [storage.md §13](../modules/storage.md#13-ampliaciones-de-e6), [authorization.md §15](../modules/authorization.md#15-ampliaciones-de-e6) e issues 0183–0185, 0204, 0205 y 0217.
