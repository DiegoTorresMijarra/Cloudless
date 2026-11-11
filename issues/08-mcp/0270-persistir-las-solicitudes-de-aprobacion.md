---
id: 0270
titulo: Persistir las solicitudes de aprobación con transiciones condicionales y deduplicación
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0036, ADR-0006, ADR-0002]
depende_de: [0269]
estado: pendiente
---

## Contexto
Las decisiones concurrentes (dos aprobaciones, aprobar y caducar, aprobar y cancelar) se resuelven con actualizaciones condicionales en PostgreSQL, y las solicitudes repetidas con un índice único parcial. Ver [approvals.md §2.1, §3.1 y §7](../../docs/modules/approvals.md#7-concurrencia-y-cambios-entre-la-solicitud-y-la-aprobación).

## Alcance
- `ApprovalsDbContext` en el esquema `approvals` con migraciones propias: tablas `ApprovalRequest` (con `AiTextJson` y `ExecutingInstanceId`) y `ConfirmationNonce`, índices de approvals.md §2.1 (incluido el único parcial `(RequesterCredentialId, Operation, ParamsHash) WHERE Status = 'Pending'`).
- `IApprovalRepository` (incluidos `TryTransitionAsync`, `ExpireDueAsync`, `MarkInterruptedAsync`, `PurgeFinishedAsync`) y `IConfirmationNonceStore` (`TryConsumeAsync` con `ON CONFLICT DO NOTHING`).
- `IApprovalsUnitOfWork`, `IApprovalsSettings` (sección `Approvals`, validada al arrancar) y publicador de eventos (Q36).
- Reglas de arquitectura del módulo (como las de los demás).

## Fuera de alcance
- Casos de uso (0271–0274).

## Criterios de aceptación
```gherkin
Escenario: transición condicional
  Dado una solicitud Pending en la versión 1
  Cuando dos tareas concurrentes llaman a TryTransitionAsync(Pending → Executing, versión 1)
  Entonces exactamente una devuelve true y la solicitud queda en la versión 2

Escenario: no se aprueba lo caducado
  Dado una solicitud Pending con ExpiresAt en el pasado
  Cuando se llama a TryTransitionAsync(Pending → Executing) con la condición de caducidad
  Entonces devuelve false y no cambia

Escenario: deduplicación
  Dado una solicitud Pending de la credencial C con la operación O y el hash H
  Cuando se inserta otra igual
  Entonces TryAddAsync devuelve false y FindPendingDuplicateAsync devuelve la existente

Escenario: deduplicación solo de pendientes
  Dado una solicitud Rejected con C, O y H
  Cuando se inserta otra igual
  Entonces se inserta

Escenario: nonce de un solo uso
  Dado un nonce J
  Cuando se consume dos veces, también tras reiniciar el Host
  Entonces la primera devuelve true y la segunda false

Escenario: tiempo límite incoherente
  Dado Approvals:ExecutionTimeout = 8 min y Approvals:ExecutingStaleAfter = 10 min
  Cuando arranca el Host
  Entonces no arranca: ExecutionTimeout tiene que ser como mucho la mitad de ExecutingStaleAfter

Escenario: ajuste fuera de rango
  Dado Approvals:Lifetime = 2 días
  Cuando arranca el Host
  Entonces no arranca y el mensaje nombra el ajuste
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Repositorio con PostgreSQL (Testcontainers): carreras reales con tareas concurrentes, índices, caducidad por lotes, purga |
| Arquitectura | Approvals solo usa `Identity.Contracts` y `Audit.Contracts` de otros módulos |

## Notas de diseño
- `ExpireDueAsync` y `MarkInterruptedAsync` actualizan por lotes con `FOR UPDATE SKIP LOCKED` **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
