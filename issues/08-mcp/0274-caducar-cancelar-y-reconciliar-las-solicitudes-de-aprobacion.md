---
id: 0274
titulo: Caducar, cancelar y reconciliar las solicitudes de aprobación con trabajos periódicos
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0036, ADR-0002]
depende_de: [0272]
estado: pendiente
---

## Contexto
Las solicitudes caducan a la hora; las de credenciales revocadas se cancelan; una ejecución cortada por una caída queda `Interrupted`; los eventos se pueden perder (Q36, sin outbox). Ver [approvals.md §6.5](../../docs/modules/approvals.md#65-trabajos-periódicos-devicecloudjobs).

## Alcance
- Trabajos en `DeviceCloud.Jobs`: `ExpireApprovals` (cada `Approvals:Maintenance:Interval`), `MarkInterruptedApprovals` (al arrancar, las `Executing` de otras instancias; después, las de la instancia actual tras `ExecutingStaleAfter`, 10 min; N7), `CancelApprovalsOfInactiveCredentials` (cada 5 min), `PurgeApprovals` (90 días) y `PurgeConfirmationNonces`, por lotes e idempotentes.
- Manejadores de `TokenRevoked`, `ClientGrantRevoked`, `OAuthClientDisabled` y `UserDeactivated` que cancelan las pendientes con `requester_revoked`.
- Eventos `ApprovalExpired`; auditoría agregada `approvals.request.expired`, `.interrupted`, `.cancelled`.

## Fuera de alcance
- Cancelación por la propia IA (0286).

## Criterios de aceptación
```gherkin
Escenario: caducidad
  Dado 3 solicitudes Pending vencidas y 1 vigente
  Cuando corre ExpireApprovals
  Entonces las 3 quedan Expired, se publican 3 ApprovalExpired y una sola entrada agregada approvals.request.expired con el recuento

Escenario: Token revocado
  Dado 2 solicitudes Pending del Token T de "ana"
  Cuando "ana" revoca T
  Entonces las 2 quedan Cancelled con reason requester_revoked

Escenario: evento perdido
  Dado que el manejador de TokenRevoked no se ejecutó (fixture)
  Cuando corre CancelApprovalsOfInactiveCredentials
  Entonces las pendientes de T quedan Cancelled igualmente

Escenario: ejecución interrumpida
  Dado una solicitud en Executing de la instancia actual desde hace 11 minutos
  Cuando corre MarkInterruptedApprovals
  Entonces queda Interrupted y se audita approvals.request.interrupted

Escenario: instancia muerta al arrancar
  Dado una solicitud en Executing desde hace 1 minuto con el ExecutingInstanceId de un proceso anterior
  Cuando arranca el Host
  Entonces queda Interrupted sin esperar a ExecutingStaleAfter, y una en Executing de la instancia actual no se toca

Escenario: idempotencia
  Cuando cada trabajo corre dos veces seguidas
  Entonces la segunda pasada no cambia nada ni audita

Escenario: purga
  Dado solicitudes terminadas hace 91 días y nonces caducados
  Cuando corren las purgas
  Entonces se borran y las recientes se conservan
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada trabajo y manejador con fakes y `TimeProvider` falso |
| Integración | Lotes con PostgreSQL; concurrencia con una aprobación en curso (no se marca `Interrupted` antes de tiempo) |

## Notas de diseño
- Mismo patrón `BackgroundService` + `PeriodicTimer` que los trabajos de E2–E4.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
