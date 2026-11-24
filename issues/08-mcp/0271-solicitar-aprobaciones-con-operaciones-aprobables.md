---
id: 0271
titulo: Solicitar aprobaciones con el registro de operaciones aprobables, límites y deduplicación
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0036, ADR-0024, ADR-0009]
depende_de: [0020, 0030, 0259, 0270]
estado: pendiente
---

## Contexto
Una IA pide una acción que necesita a un humano: Approvals valida con la operación del módulo dueño y con el principal de la IA, guarda la solicitud y avisa. Ver [approvals.md §3.2, §3.3 y §6.1](../../docs/modules/approvals.md#61-solicitar).

## Alcance
- `IApprovalOperation` y tipos asociados en `Approvals.Contracts` (approvals.md §3.2); registro en DI por operación (nombre único: dos registros con el mismo nombre hacen fallar el arranque).
- `IApprovalsFacade.RequestAsync` y caso de uso `RequestApproval`: solo credenciales de IA (Token `Ai` o Sesión `OAuthClient` con concesión); canonicaliza y calcula el hash; deduplica; límites `MaxPendingPerCredential` (10) y `MaxPendingPerUser` (50); `PrepareAsync` con el principal de la IA; guarda con `ExpiresAt` a 1 h; audita `approvals.request.created`; publica `ApprovalRequested`.
- `RequesterLabel`: nombre del Token o `displayName` del cliente, guardado tal cual.
- `aiText` de `PrepareAsync` guardado aparte del resumen (N5); `similarInterruptedId` si hay una equivalente `Interrupted` en las últimas 24 h (N7).
- Una operación de prueba (`test.noop`, solo en tests) para probar el mecanismo sin depender de otros módulos.

## Fuera de alcance
- Decidir (0272), consultar (0273), caducar (0274) y las operaciones reales de cada módulo (0284, 0287–0290).

## Criterios de aceptación
```gherkin
Escenario: solicitud creada
  Dado un Token de IA de "ana" y la operación test.noop que acepta {"x":1}
  Cuando se llama a RequestAsync con {"x":1}
  Entonces se crea una solicitud Pending con OwnerUserId "ana", RequesterKind Token, ExpiresAt a 1 h, se audita approvals.request.created y se publica ApprovalRequested

Escenario: deduplicación
  Dado esa solicitud pendiente
  Cuando el mismo Token la pide otra vez con {"x":1.0}
  Entonces devuelve Existing con el mismo approvalId y no crea otra

Escenario: la operación la rechaza
  Dado test.noop configurada para devolver Rejected(node_not_found)
  Cuando se pide
  Entonces devuelve Rejected(node_not_found) y no se guarda nada

Escenario: demasiadas pendientes
  Dado MaxPendingPerCredential 2 y dos solicitudes pendientes del Token
  Cuando pide una tercera distinta
  Entonces devuelve TooMany con retryAfter hasta la caducidad más cercana

Escenario: una Sesión Pwa no pide aprobaciones
  Dado una Sesión Pwa de "ana"
  Cuando se llama a RequestAsync
  Entonces se rechaza con interactive_session_not_allowed

Escenario: permiso denegado, Sesión Device
  Dado la Sesión Device del "Portátil" de "ana"
  Cuando se llama a RequestAsync
  Entonces se rechaza con 403 session_kind_not_allowed (regla D2; auditoría de coherencia, 2026-11-24), no con interactive_session_not_allowed

Escenario: API key
  Dado un Token de tipo api_key
  Cuando se llama a RequestAsync
  Entonces se rechaza con token_kind_not_allowed

Escenario: solicitud igual a una interrumpida
  Dado una solicitud de T con test.noop {"x":1} que quedó Interrupted hace 2 horas
  Cuando T vuelve a pedir test.noop {"x":1}
  Entonces se crea una solicitud nueva con similarInterruptedId apuntando a la interrumpida

Escenario: operación desconocida
  Cuando se pide la operación "nada.existe"
  Entonces devuelve Rejected(unknown_operation)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Caso de uso con fakes: cada escenario, auditoría y evento |
| Integración | Deduplicación con dos peticiones concurrentes iguales contra PostgreSQL |

## Notas de diseño
- Approvals nunca referencia otros módulos para ejecutar: cada módulo registra sus `IApprovalOperation` **(decisión local, como `ISettingCatalogContribution`)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
