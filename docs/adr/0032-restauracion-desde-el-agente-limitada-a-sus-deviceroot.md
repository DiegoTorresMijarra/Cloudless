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
- **Solo lectura**: la restauración nunca cambia nada en el servidor (no restaura Versiones ni saca Nodos de la papelera). Solo se restauran Nodos activos.
- El contenido se descarga con la cabecera `Authorization` (un cliente .NET la puede enviar); los tickets de descarga siguen siendo solo de la PWA.
- La API REST de Storage no cambia y sigue aceptando una Sesión `Device` dentro de su alcance, como desde E3; el agente no la usa.
- En el equipo: no sobrescribe por defecto (carpeta nueva o salta lo que existe); `--overwrite` explícito mueve el fichero reemplazado a la papelera del sistema si es posible; los nombres se sanean y ninguna escritura sale de la carpeta destino ([agente-pc.md §9](../modules/agente-pc.md#9-restauración)).

## Consecuencias
- Positivas:
  - Una credencial de Dispositivo robada solo lee lo que ese Dispositivo ya subió; el límite no depende de que `IDeviceReachContributor` siga vacío.
  - El agente depende solo del protocolo versionado.
- Negativas:
  - Endpoints y DTOs nuevos que mantener, con su límite de peticiones y su auditoría.
  - El agente no restaura lo que está en la papelera ni lo que otro Dispositivo o la PWA subió fuera de sus `DeviceRoot`; para eso está la PWA.
- Implementación: [backup.md §15](../modules/backup.md#15-ampliaciones-de-e6), [storage.md §13](../modules/storage.md#13-ampliaciones-de-e6) e issues 0183–0185, 0204 y 0205.
