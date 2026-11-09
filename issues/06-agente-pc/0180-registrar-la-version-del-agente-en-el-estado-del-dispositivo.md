---
id: 0180
titulo: Registrar la versión del agente en el estado del Dispositivo
epica: E6 Agente PC
tipo: feature
tamaño: S
adrs: [ADR-0031, ADR-0010, ADR-0013]
depende_de: [0108, 0110, 0127, 0150]
estado: pendiente
---

## Contexto
Decisión del usuario para E6: el agente informa de su versión y la PWA la muestra, junto con el aviso de versión nueva o de protocolo no compatible (`426`). Ver [backup.md §15.2](../../docs/modules/backup.md#152-versión-del-agente) y [protocolo-backup.md §8.2](../../docs/modules/protocolo-backup.md#82-versión-del-agente).

## Alcance
- Parser de la cabecera opcional `DeviceCloud-Agent: <producto>/<versión> (<sistema>; <arquitectura>)` con los valores admitidos y 128 caracteres como mucho; una cabecera mal formada se ignora y se registra como aviso (como mucho una vez por hora y Dispositivo).
- `DeviceBackupState` gana `AgentProduct`, `AgentVersion`, `AgentOs`, `AgentArch`, `AgentReportedAt`, `LastProtocolRejectedAt` y `LastRejectedProtocolVersion` (migración). Se escriben con la escritura limitada de `LastContactAt` y, además, en cuanto cambia la versión.
- El filtro de versión de 0108, al responder `426` a una Sesión `Device`, anota `LastProtocolRejectedAt`, la versión rechazada y la cabecera del agente (como mucho una escritura por minuto).
- `GET /api/backup/devices/{deviceId}/status`, `IBackupQueries.GetDeviceSummaryAsync` y `GET /api/admin/health/backup` ganan `agent` y `protocolRejectedAt` (aditivo).

## Fuera de alcance
- `latestAgentVersion` y `updateAvailable` (0181, necesitan el catálogo). Pantalla (0210).

## Criterios de aceptación
```gherkin
Escenario: el agente informa de su versión
  Dado el "Portátil" de "lucia" sin versión registrada
  Cuando su agente llama a GET /api/backup/device/jobs con DeviceCloud-Agent "devicecloud-agent-pc/1.4.2 (windows; x64)"
  Entonces GET /api/backup/devices/{id}/status para "lucia" devuelve agent con version "1.4.2", os "windows" y arch "x64"

Escenario: cambio de versión antes del límite de escritura
  Dado la versión 1.4.2 registrada hace 10 s
  Cuando el agente llama con "devicecloud-agent-pc/1.5.0 (windows; x64)"
  Entonces el estado muestra 1.5.0 sin esperar al límite de escritura

Escenario: error, cabecera mal formada
  Dado el agente
  Cuando llama con DeviceCloud-Agent "foo bar"
  Entonces la petición responde como sin la cabecera, la versión registrada no cambia y el log del servidor tiene un aviso

Escenario: protocolo rechazado
  Dado el agente con DeviceCloud-Protocol: 7
  Cuando llama a GET /api/backup/device/jobs
  Entonces responde 426 protocol_unsupported y el estado del Dispositivo muestra protocolRejectedAt y la versión del agente de esa petición

Escenario: permiso denegado a otro usuario
  Dado "pedro" sin relación con "lucia"
  Cuando pide GET /api/backup/devices/{id}/status del "Portátil"
  Entonces responde 404 device_not_found y se audita backup.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Parser de la cabecera (tabla de casos válidos e inválidos, longitud, SemVer) |
| Integración | Registro con Sesiones `Device`, límite de escritura, `426` con anotación, campos aditivos en el estado y en el panel de salud |

## Notas de diseño
- La cabecera no es obligatoria: un agente sin ella sigue funcionando (protocolo versión 1).
- La anotación del `426` la hace el filtro llamando al caso de uso `RecordProtocolRejection` de Backup (los adaptadores de entrada solo llaman a casos de uso, ADR-0002), con el `DeviceId` del principal y sin tocar la petición rechazada (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
