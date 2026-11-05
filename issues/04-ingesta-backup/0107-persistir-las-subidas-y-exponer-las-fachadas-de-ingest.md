---
id: 0107
titulo: Persistir las subidas y exponer las fachadas de registro y consulta de Ingest
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0006, ADR-0012]
depende_de: [0044, 0105]
estado: pendiente
---

## Contexto
Ingest no conoce los Jobs: recibe de Backup una entrada de manifiesto autorizada (`UploadGrant`) y la guarda como subida. Este issue crea el esquema `ingest`, las fachadas `IIngestUploads` e `IIngestQueries` y las reglas de arquitectura del módulo. Ver [ingest.md §2.1](../../docs/modules/ingest.md#21-tablas) y [§3.2](../../docs/modules/ingest.md#32-fachadas-públicas-devicecloudingestcontracts).

## Alcance
- `IngestDbContext` (esquema `ingest`) y migraciones: `Upload` e `IngestMaintenanceRun`, con los índices de ingest.md §2.1 (único (`CorrelationId`, `GrantKey`), único `TusResourceId`).
- `IUploadRepository`, `IIngestUnitOfWork` (reintento como en 0044) e `IIngestMaintenanceLock`.
- Fachada `IIngestUploads`: `RegisterAsync` (idempotente por (`CorrelationId`, `GrantKey`), en `Waiting` o `Ready`), `ActivateAsync(correlationId, quotaReservationId)` (fija la reserva en todas las subidas `Waiting` y las pasa a `Ready` en **una** transacción, revisión del PR #9, B1), `CancelAsync` y `CancelUploadsAsync` (no terminales → `Cancelled`, `Finalizing` → `CancelRequested`; borran el staging de las canceladas).
- Fachada `IIngestQueries`: `GetAsync`, `GetManyAsync`, `GetLastActivityAsync`.
- Constantes `IngestAuditActions` y eventos `UploadCommitted` y `UploadFailed` en `Ingest.Contracts`, con `IIngestEventPublisher` e `IIngestEventHandler<T>`.
- `IIngestSettings` con los valores de ingest.md §8, validados al arrancar.
- Tests de arquitectura: `Ingest.Domain` sin EF Core ni ASP.NET Core; `Ingest.Application` solo referencia `Identity.Contracts`, `Storage.Contracts` y `Audit.Contracts`, **nunca** `Backup.Contracts`.

## Fuera de alcance
- Endpoint tus y finalización (0115, 0116). Quién registra y cuándo (0112).

## Criterios de aceptación
```gherkin
Escenario: registro idempotente
  Dado una concesión con CorrelationId R1 y GrantKey E1
  Cuando se llama dos veces a RegisterAsync con ella
  Entonces hay una sola subida y las dos llamadas devuelven el mismo UploadId

Escenario: activar las subidas de una Ejecución
  Dado tres subidas Waiting de R1 y una de R2
  Cuando se llama a ActivateAsync(R1, Q1)
  Entonces las tres de R1 pasan a Ready con QuotaReservationId Q1 y la de R2 sigue Waiting sin reserva

Escenario: cancelar con una finalización en curso
  Dado una subida de R1 en Receiving con staging y otra en Finalizing
  Cuando se llama a CancelAsync(R1)
  Entonces la primera queda Cancelled con el staging borrado y la segunda queda Finalizing con CancelRequested

Escenario: error, ajuste fuera de rango
  Dado Ingest:MaxPatchBytes = 0
  Cuando arranca el Host
  Entonces no arranca y el error nombra el ajuste

Escenario: permiso denegado entre módulos
  Dado un tipo de Ingest.Application que referencia DeviceCloud.Backup.Contracts
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan: Ingest no puede conocer los Jobs

Escenario: activación atómica con la reserva (B1)
  Dado tres subidas Waiting de R1 y un fallo inyectado en el harness al actualizar la tercera
  Cuando se llama a ActivateAsync(R1, Q1)
  Entonces ninguna pasa a Ready; al repetir sin el fallo, las tres quedan Ready con Q1
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Fachadas con el fake de staging de 0105 |
| Integración | Migraciones, índices y fachadas con PostgreSQL; registro concurrente de la misma concesión |
| Arquitectura | Reglas del módulo Ingest |

## Notas de diseño
- `UploadId` aleatorio de 128 bits, no `uuid` v7 (decisión local, ingest.md §2.1).
- `GrantKey` lo elige Backup (el `EntryId`, y el número de intento en un `replan`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
