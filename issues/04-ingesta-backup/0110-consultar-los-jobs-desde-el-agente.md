---
id: 0110
titulo: Consultar los Jobs desde el agente con la Sesión Device
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: S
adrs: [ADR-0010, ADR-0011, ADR-0031, ADR-0013]
depende_de: [0108, 0109]
estado: pendiente
---

## Contexto
Decisión del usuario: el agente ejecuta la pauta y recoge «ejecutar ahora» en su siguiente consulta periódica; la Sesión `Device` solo lee sus Jobs. La última conexión operativa del agente vive en Backup (Q18). Ver [backup.md §6.2](../../docs/modules/backup.md#62-consulta-periódica-del-agente) y protocolo-backup.md §4.2.

## Alcance
- Caso de uso `GetDeviceJobs` y `GET /api/backup/device/jobs` (DTO `DeviceJobsResponse` de 0108): Jobs no borrados del Dispositivo del principal, con `revision`, pauta, orígenes (con `clientPath`), filtros, `deleteMode`, `deviceRootNodeId` y `runRequested`.
- `ETag` = hash del conjunto ordenado (`JobId`, `Revision`, `Enabled`, `DeletedAt`, `RunRequestedAt`) de todos los Jobs del Dispositivo, incluidos los borrados (revisión del PR #9, B3: la máxima `Revision` no cambia al crear o borrar un Job), y `304` con `If-None-Match`.
- `DeviceBackupState.LastContactAt` y `LastProtocolVersion`, como mucho una escritura por `LastContactWriteThrottle`.

## Fuera de alcance
- Abrir Ejecuciones (0111). Panel de estado del Dispositivo (0127).

## Criterios de aceptación
```gherkin
Escenario: el agente lee sus Jobs
  Dado el "Móvil" de "lucia" con dos Jobs (uno desactivado) y un Job borrado
  Cuando llama a GET /api/backup/device/jobs con DeviceCloud-Protocol: 1
  Entonces responde 200 con los dos Jobs no borrados, cada uno con su revision, y LastContactAt se actualiza

Escenario: nada cambió
  Dado la ETag de la respuesta anterior
  Cuando vuelve a llamar con If-None-Match
  Entonces responde 304

Escenario: ejecutar ahora llega al agente
  Dado que "lucia" pide POST /api/backup/jobs/{id}/run-now
  Cuando el agente llama con la ETag anterior
  Entonces responde 200 y ese Job trae runRequested true

Escenario: error, versión de protocolo no admitida
  Dado el agente
  Cuando llama sin la cabecera DeviceCloud-Protocol
  Entonces responde 426 protocol_unsupported

Escenario: solo sus Jobs
  Dado el "PC" de "lucia" con un Job propio
  Cuando el "Móvil" llama a GET /api/backup/device/jobs
  Entonces la respuesta no incluye el Job del "PC"

Escenario: permiso denegado a una Sesión Pwa en el endpoint del agente
  Dado "lucia" con una Sesión Pwa
  Cuando llama a GET /api/backup/device/jobs
  Entonces responde 403 device_session_required y se audita backup.access.denied

Escenario: Job nuevo con la ETag anterior (B3)
  Dado la ETag de una respuesta con un Job de Revision 1
  Cuando "lucia" crea otro Job del "Móvil" con POST /api/backup/jobs y el agente vuelve a llamar con esa ETag
  Entonces responde 200 con los dos Jobs

Escenario: Job borrado con la ETag anterior (B3)
  Dado la ETag de una respuesta con dos Jobs
  Cuando "lucia" borra uno con DELETE /api/backup/jobs/{id} y el agente vuelve a llamar con esa ETag
  Entonces responde 200 con un solo Job
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Caso de uso con fakes: filtrado, `ETag`, escritura limitada de `LastContactAt` |
| Integración | Endpoint con Sesiones `Device` reales de dos Dispositivos y una Sesión `Pwa` |

## Notas de diseño
- `ClientPath` solo viaja al propio Dispositivo; nunca se audita ni aparece en eventos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
