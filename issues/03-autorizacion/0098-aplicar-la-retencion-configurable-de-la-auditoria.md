---
id: 0098
titulo: Aplicar la retención configurable de la auditoría
epica: E3 Autorización
tipo: feature
tamaño: S
adrs: [ADR-0006, ADR-0017]
depende_de: [0060, 0089]
estado: pendiente
---

## Contexto
Decisión del usuario: la retención de la auditoría es configurable. Dividido de 0089. Ver [authorization.md §8.5](../../docs/modules/authorization.md#85-retención).

## Alcance
- Puerto interno `IAuditMaintenance` en `Audit.Application` (no en `Audit.Contracts`) con el borrado por lotes de las entradas cuyo `LastAt` es anterior a `ahora − Audit:RetentionDays`.
- Trabajo `PurgeExpiredAudit` en `DeviceCloud.Jobs` (cada `Audit:Maintenance:RetentionInterval`, patrón de `BackgroundService` de 0060), que escribe `audit.retention.applied` con el número de entradas borradas. Constante en `Audit.Contracts` (`AuditAuditActions`).
- Ajustes `Audit:RetentionDays` (365 por defecto, 30–3650) y `Audit:Maintenance:RetentionInterval`, validados al arrancar.
- `IAuditLog` sigue sin operaciones de modificación ni de borrado.

## Fuera de alcance
- Consulta (0090). Exportar la auditoría antes de borrarla (E10, si se pide).

## Criterios de aceptación
```gherkin
Escenario: retención
  Dado Audit:RetentionDays = 30, un TimeProvider falso y entradas con LastAt de hace 40 y de hace 10 días
  Cuando corre PurgeExpiredAudit
  Entonces solo quedan las recientes y se registra audit.retention.applied con el número de borradas

Escenario: una entrada agregada reciente no se borra
  Dado una entrada con At de hace 40 días y LastAt de hace 1 día
  Cuando corre PurgeExpiredAudit
  Entonces la entrada se conserva

Escenario: ajuste no válido
  Dado Audit__RetentionDays = 5
  Cuando arranca el Host
  Entonces no arranca y el mensaje nombra el ajuste

Escenario: ningún módulo puede borrar auditoría
  Dado los ensamblados de los módulos
  Cuando se inspeccionan sus referencias
  Entonces solo DeviceCloud.Jobs y Audit usan IAuditMaintenance
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Borrado por lotes con PostgreSQL y un millón de entradas; el trabajo con `TimeProvider` falso |
| Arquitectura | `IAuditMaintenance` no está en `Audit.Contracts` |

## Notas de diseño
- El valor de 365 días es una decisión local; la retención por `LastAt` evita borrar una entrada agregada que sigue recibiendo repeticiones.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
