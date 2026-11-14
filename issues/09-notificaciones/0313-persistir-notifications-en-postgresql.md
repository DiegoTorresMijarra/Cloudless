---
id: 0313
titulo: Persistir Notifications en PostgreSQL con la cola de entregas, la deduplicación y las reglas de arquitectura
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0006, ADR-0022, ADR-0038]
depende_de: [0312]
estado: pendiente
---

## Contexto
Decisión del usuario: cola en base de datos que sobrevive a reinicios. Ver [notifications.md §3](../../docs/modules/notifications.md#3-modelo-de-datos) y §8.1.

## Alcance
- Esquema `notifications` con migraciones propias: tablas de §3.1, incluida `NoticeSource(SourceKey PK, NoticeId)` (N5, revisión del PR #20), e índices ( `(RecipientUserId, GroupKey)` parcial sin leer, `(State, NextAttemptAt)` parcial, `EndpointHash` único, `AndroidChannel.DeviceId` único).
- `IDeliveryStore.ClaimAsync(batch, lease, owner)` con `FOR UPDATE SKIP LOCKED`; liberación de *leases* vencidos.
- `ISecretProtector` con Data Protection (propósitos `DeviceCloud.Notifications.v1.<campo>`); un valor no desprotegible devuelve `null`.
- Reglas de arquitectura: `Notifications.Domain`/`Application` sin EF Core ni ASP.NET Core; `Notifications.Application` solo con los `Contracts` de [§4.3](../../docs/modules/notifications.md#43-fachadas-y-eventos-de-otros-módulos-que-usa-notifications); ningún `Domain` ni `Application` de otro módulo referencia `Notifications.Contracts`.

## Fuera de alcance
- Casos de uso (0316 en adelante). Adaptador HTTP (0328).

## Criterios de aceptación
```gherkin
Escenario: deduplicación por SourceKey
  Cuando se registran dos veces en NoticeSource el mismo SourceKey
  Entonces solo queda una fila y la segunda inserción informa de que ya existía, sin error

Escenario: dos despachadores reclaman a la vez
  Dadas 100 entregas Pending
  Cuando dos instancias de ClaimAsync reclaman lotes de 50 a la vez
  Entonces ninguna entrega se reclama dos veces

Escenario: lease vencido
  Dada una entrega Sending con LeaseUntil vencido
  Cuando se liberan los leases
  Entonces vuelve a Pending sin perder Attempts

Escenario: error, secreto ilegible
  Dado un secreto protegido con una clave que ya no está en el anillo
  Cuando se desprotege
  Entonces devuelve null y no lanza

Escenario: permiso denegado (arquitectura)
  Dado Backup.Application referenciando Notifications.Contracts
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Migraciones, repositorios, reclamo concurrente y *leases* con PostgreSQL (Testcontainers) |
| Arquitectura | Reglas de capas y de referencias |

## Notas de diseño
- `Endpoint`, `P256dh`, `Auth`, URL, token de ntfy y secretos HMAC solo protegidos; `EndpointHash` permite la unicidad sin desproteger.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
