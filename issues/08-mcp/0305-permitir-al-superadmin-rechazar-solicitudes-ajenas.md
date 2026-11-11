---
id: 0305
titulo: Permitir al superadmin rechazar solicitudes ajenas como freno de emergencia y avisar al dueño
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0036, ADR-0025]
depende_de: [0272, 0273]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q113](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11): el superadmin puede **rechazar** las solicitudes de otros como freno de emergencia, en su Sesión `Pwa`; rechazar nunca ejecuta nada. Sigue sin poder aprobarlas. Se audita y el dueño lo ve en su bandeja. ADR-0036 lo marcaba como provisional y no se edita. Ver [approvals.md §5 y §6.3](../../docs/modules/approvals.md#63-rechazar).

## Alcance
- `RejectRequest` admite al superadmin (Sesión `Pwa`) sobre cualquier solicitud `Pending`, con `If-Match` y la misma transición condicional; `ApproveRequest` sigue respondiendo `403 approval_owner_only`.
- Columnas `DecidedBySuperadmin` y `OwnerAcknowledgedAt`; auditoría `approvals.request.rejected_by_superadmin`; `ApprovalDecided` con `DecidedBySuperadmin`.
- `GET /api/approvals/summary` → `{pending, rejectedBySuperadmin}`; el detalle y la lista devuelven `decidedBy` (con `isSuperadmin`), `rejectedBySuperadmin` y `canReject`.
- `POST /api/approvals/{id}/acknowledge` (dueño, idempotente) y caso de uso `AcknowledgeApprovalNotice`.
- `get_approval` muestra `rejected` sin decir quién la rechazó.

## Fuera de alcance
- La pantalla (0306) y el aviso por Web Push (E9).

## Criterios de aceptación
```gherkin
Escenario: el superadmin rechaza una solicitud ajena
  Dado una solicitud Pending de la IA de "ana" en la versión 1
  Cuando el superadmin la rechaza desde su Sesión Pwa con If-Match "1"
  Entonces responde 204, queda Rejected con DecidedBySuperadmin, se audita approvals.request.rejected_by_superadmin, se publica ApprovalDecided con DecidedBySuperadmin y no se ejecuta nada

Escenario: el dueño ve el aviso
  Dado esa solicitud rechazada por el superadmin
  Cuando "ana" pide GET /api/approvals/summary
  Entonces rejectedBySuperadmin es 1; al llamar a acknowledge pasa a 0 y una segunda llamada responde 204 sin cambios

Escenario: el superadmin sigue sin poder aprobar
  Cuando el superadmin aprueba una solicitud de "ana"
  Entonces responde 403 approval_owner_only

Escenario: permiso denegado: un admin no rechaza las de sus usuarios
  Dado "luis", admin gestor de "ana"
  Cuando rechaza una solicitud de "ana"
  Entonces responde 404 approval_not_found y se audita approvals.access.denied

Escenario: fuera de la Sesión Pwa
  Dado una API key del superadmin, o una Sesión OAuthClient del superadmin con dc.api
  Cuando llama a POST /api/approvals/{id}/reject sobre una solicitud ajena
  Entonces responde 403 interactive_session_required y la solicitud sigue Pending

Escenario: un Token de IA en la API REST
  Dado un Token de IA (dc_ai_) del superadmin
  Cuando llama a POST /api/approvals/{id}/reject
  Entonces responde 401 invalid_token con code token_kind_not_allowed (U1) y la solicitud sigue Pending

Escenario: carrera con el dueño
  Cuando el superadmin rechaza y "ana" aprueba la misma solicitud a la vez
  Entonces gana una sola transición; la otra recibe 409 approval_not_pending o 412, y si ganó el rechazo no se ejecuta nada

Escenario: la IA no sabe quién la rechazó
  Cuando la credencial de la IA llama a get_approval
  Entonces ve status rejected sin datos del superadmin

Escenario: acknowledge de una ajena
  Cuando "luis" llama a acknowledge sobre una solicitud de "ana"
  Entonces responde 404 approval_not_found
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Rechazo por dueño, superadmin, admin y otro usuario; aviso y su reconocimiento |
| Integración | Endpoints con PostgreSQL; carrera real entre el rechazo del superadmin y la aprobación del dueño |

## Notas de diseño
- Si el superadmin es el dueño, es un rechazo normal (`approvals.request.rejected`, sin aviso).
- Ocultar a la IA quién rechazó es decisión local (approvals.md §6.3).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
