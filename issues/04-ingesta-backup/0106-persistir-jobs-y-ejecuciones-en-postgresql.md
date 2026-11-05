---
id: 0106
titulo: Persistir Jobs, Ejecuciones y planes de Backup en PostgreSQL
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0006, ADR-0017]
depende_de: [0044, 0104]
estado: pendiente
---

## Contexto
Esquema `backup` con las tablas de [backup.md §2.1](../../docs/modules/backup.md#21-tablas), los repositorios de §3.1, la unidad de trabajo con reintento (mismo contrato que `IStorageUnitOfWork` de 0044), los ajustes y los tests de arquitectura del módulo.

## Alcance
- `BackupDbContext` (esquema `backup`) y migraciones: `BackupJob`, `JobSource`, `DeviceBackupState`, `BackupRun`, `BackupRunBatch`, `BackupRunEntry`, `RunIssue`, `PendingDeletion`, `PendingDeletionItem`, `BackupMaintenanceRun`.
- Índices: único (`DeviceId`, `NormalizedName`) de Jobs no borrados; único (`DeviceRootNodeId`, `NormalizedName`) de orígenes de Jobs no borrados del mismo Dispositivo; **único parcial (`JobId`) de Ejecuciones activas**; único parcial (`JobId`) de `PendingDeletion` pendientes; único parcial (`RunId`, `NormalizedKey`) de entradas aceptadas.
- Repositorios de backup.md §3.1, incluido `IBackupRunRepository.TryAddAsync` que traduce la violación del índice de Ejecución activa en `AlreadyActive(existente)`. Inserción de un lote de hasta 1000 entradas en una sola sentencia.
- `IBackupUnitOfWork` (reintento ante `40P01`/`40001`, `BackupBusyException`) e `IBackupMaintenanceLock` (`pg_advisory_lock` en conexión dedicada, como 0060).
- Constantes `BackupAuditActions` (backup.md §8.2) y eventos de §8.1 en `Backup.Contracts`, con `IBackupEventPublisher` (tras el commit, sin outbox) e `IBackupEventHandler<T>`.
- `IBackupSettings` con los valores de backup.md §9, validados al arrancar (un valor fuera de rango impide arrancar el Host).
- Tests de arquitectura: `Backup.Domain` sin EF Core ni ASP.NET Core; `Backup.Application` solo referencia los `Contracts` de Identity, Authorization, Storage, Ingest y Audit.

## Fuera de alcance
- Casos de uso y API (0109 y siguientes). Persistencia de Ingest (0107).

## Criterios de aceptación
```gherkin
Escenario: una sola Ejecución activa por Job
  Dado un Job con una Ejecución en Planning
  Cuando se llama a TryAddAsync con otra Ejecución del mismo Job
  Entonces devuelve AlreadyActive con la existente y no inserta nada

Escenario: dos inserciones concurrentes
  Dado un Job sin Ejecución activa
  Cuando dos transacciones llaman a TryAddAsync a la vez
  Entonces exactamente una inserta y la otra recibe AlreadyActive con esa misma Ejecución

Escenario: orígenes de dos Jobs en el mismo DeviceRoot
  Dado un Job del Dispositivo D con el origen "DCIM" en el DeviceRoot R
  Cuando se guarda otro Job de D con el origen "dcim" en R
  Entonces la base de datos lo rechaza

Escenario: lote de 1000 entradas
  Dado un lote con 1000 entradas
  Cuando se guarda con AddBatchAsync
  Entonces se inserta con una sola sentencia y FindByKeysAsync encuentra todas por su clave normalizada

Escenario: error, ajuste fuera de rango
  Dado Backup:ManifestBatchMaxEntries = 0 en la configuración
  Cuando arranca el Host
  Entonces no arranca y el error nombra el ajuste

Escenario: permiso denegado entre módulos
  Dado un tipo de Backup.Application que referencia DeviceCloud.Storage.Infrastructure
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan con la regla de dependencias entre módulos
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Migraciones y repositorios con PostgreSQL (Testcontainers); índices únicos bajo concurrencia; reintento de la unidad de trabajo ante `40P01` |
| Arquitectura | Reglas del módulo Backup |

## Notas de diseño
- Sin claves foráneas hacia otros esquemas (decisión local, como Storage y Authorization).
- Orden de bloqueos dentro de `backup`: `BackupJob` → `BackupRun` → lotes y entradas (por `EntryId`) → `PendingDeletion` ([backup.md §6.14](../../docs/modules/backup.md#614-transacciones-entre-módulos)).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
