---
id: 0122
titulo: Cortar las Ejecuciones de Dispositivos revocados, en relink_required o de usuarios desactivados
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0008, ADR-0013]
depende_de: [0033, 0119]
estado: pendiente
---

## Contexto
Decisión del usuario: un Dispositivo revocado o en `relink_required` corta sus Ejecuciones y subidas en la siguiente petición. La autenticación de E1 ya rechaza sus peticiones; falta cerrar sus Ejecuciones, cancelar sus subidas y liberar sus reservas. [Q36](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): sin outbox, un consumidor que no se puede reconciliar con eventos debe reconciliarse con el estado de otros módulos; `relink_required` no tiene evento. Ver [backup.md §6.11](../../docs/modules/backup.md#611-dispositivo-revocado-en-relink_required-o-usuario-desactivado).

## Alcance
- Manejadores idempotentes de `DeviceRevoked` (→ `Cancelled`, `device_revoked`) y `UserDeactivated` (→ `Cancelled`, `user_deactivated`, en todos los Dispositivos del usuario), con `RunTerminator` (0111).
- Trabajo `ReconcileDevices` (cada 15 min, propuesta local): para cada Dispositivo con Ejecuciones activas, `GetDeviceSummaryAsync`; `RelinkRequired` → `Failed` (`device_relink_required`); `Revoked` o usuario desactivado → lo de los manejadores (eventos perdidos).
- `BackupMaintenanceRun` y `IBackupMaintenanceLock` para el trabajo.
- **Ejecuciones anteriores a una revinculación** (decisión local, revisión del PR #10): el resumen de `IIdentityQueries.GetDeviceSummaryAsync` (0048) gana `RelinkedAt` (cambio aditivo en `Identity.Contracts`). `ReconcileDevices` y la apertura de una Ejecución (`OpenRun`, 0111, paso 4 de backup.md §6.3) pasan a `Failed` (`device_relink_required`) las Ejecuciones activas con `StartedAt < RelinkedAt`; la apertura crea después una nueva. Así una revinculación rápida (forzada con 0135 o tras una reutilización) no deja al agente nuevo una Ejecución abierta con la credencial anterior.

## Fuera de alcance
- Comprobación del Dispositivo antes del alta en Ingest (0116). Abandono por inactividad (0123).

## Criterios de aceptación
```gherkin
Escenario: Dispositivo revocado
  Dado el "Móvil" con una Ejecución en Uploading, 2 subidas Receiving y una reserva
  Cuando "lucia" lo revoca con POST /api/devices/{id}/revoke
  Entonces la Ejecución queda Cancelled con endReason device_revoked, las subidas quedan Cancelled con el staging borrado, la reserva queda Released y se publica BackupRunFailed

Escenario: la siguiente petición del Dispositivo revocado
  Dado el "Móvil" revocado
  Cuando el agente envía un PATCH o un lote
  Entonces responde 401

Escenario: Dispositivo en relink_required
  Dado el "Móvil" con una Ejecución activa y su Device pasado a RelinkRequired desde el harness (CredentialId null con el repositorio de Identity)
  Cuando corre ReconcileDevices
  Entonces la Ejecución queda Failed con endReason device_relink_required y la reserva se libera

Escenario: revinculación rápida, el agente nuevo no hereda la Ejecución
  Dado el "Móvil" con una Ejecución en Uploading y una reserva, pasado a RelinkRequired y revinculado sobre el mismo Device antes de que corra ReconcileDevices (menos de 15 min)
  Cuando el agente revinculado llama a POST /api/backup/runs para el mismo Job
  Entonces la Ejecución anterior queda Failed con endReason device_relink_required y su reserva se libera, y la respuesta es 201 con una Ejecución nueva; si en su lugar corre antes ReconcileDevices, el resultado para la anterior es el mismo

Escenario: usuario desactivado
  Dado "lucia" con Ejecuciones activas en el "Móvil" y en el "PC"
  Cuando el superadmin llama a POST /api/admin/users/{id}/deactivate
  Entonces ambas quedan Cancelled con endReason user_deactivated

Escenario: error, evento perdido
  Dado el "Móvil" revocado sin que el manejador recibiera DeviceRevoked (publicador desactivado en el harness)
  Cuando corre ReconcileDevices
  Entonces la Ejecución queda Cancelled con endReason device_revoked

Escenario: las Versiones ya creadas se conservan
  Dado una Ejecución con 3 subidas Committed antes de la revocación
  Cuando se corta la Ejecución
  Entonces las 3 Versiones siguen existiendo

Escenario: permiso denegado, revocar un Dispositivo ajeno no corta nada
  Dado "pablo" con una Sesión Pwa
  Cuando llama a POST /api/devices/{id}/revoke del "Móvil" de "lucia"
  Entonces responde 404 device_not_found y la Ejecución de "lucia" sigue activa
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Manejadores y reconciliación con fakes: cada estado del Dispositivo, idempotencia |
| Integración | PostgreSQL + Identity + Ingest reales: revocación, `RelinkRequired`, desactivación, evento perdido |

## Notas de diseño
- Tras revincular (mismo `Device`, Q34), el agente abre una Ejecución nueva; la cortada no se reanuda. Comparar con `RelinkedAt` cubre también la revinculación que ocurre entre dos pasadas de `ReconcileDevices` (decisión local; alternativa descartada: un evento `DeviceRelinked`, que necesitaría reconciliación igualmente).
- Frecuencia del trabajo: propuesta local.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
