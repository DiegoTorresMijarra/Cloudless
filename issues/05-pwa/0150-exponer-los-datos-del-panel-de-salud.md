---
id: 0150
titulo: Exponer los datos del panel de salud del superadmin
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0005, ADR-0025, ADR-0002]
depende_de: [0060, 0124, 0125, 0127]
estado: pendiente
---

## Contexto
Decisión del usuario: panel de salud solo para el superadmin, sin réplica (los errores de réplica los añade E10): disco del almacén de Blobs y del staging, trabajos de mantenimiento, últimos backups y Jobs atrasados por Dispositivo. La arquitectura §7 lo pedía en la línea de observabilidad. Cada módulo expone su parte y la PWA las compone. Ver [storage.md §12.7](../../docs/modules/storage.md#127-capacidad-del-almacén-de-blobs-panel-de-salud), [ingest.md §12.11](../../docs/modules/ingest.md#1211-panel-de-salud-staging) y [backup.md §14.2](../../docs/modules/backup.md#142-panel-de-salud-backups).

## Alcance
- Storage: puerto `IBlobStoreCapacityProbe` con adaptador FileSystem (`DriveInfo`) y S3 (`null`, [Q92](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); `GET /api/admin/health/storage` con el disco, la última ejecución de cada trabajo de mantenimiento y las miniaturas pendientes y fallidas; `Storage:Health:FreeSpaceWarnPercent`.
- Ingest: `IUploadStagingStore.GetCapacityAsync` (aditivo, con su caso en la suite de contrato de 0105); `GET /api/admin/health/ingest` con el staging (`committedBytes`), las subidas abiertas por clase y los trabajos.
- Backup: `IBackupQueries.GetHealthAsync` y `GET /api/admin/health/backup?includeRevoked=` con los Dispositivos de todos los usuarios, su última conexión, la última Ejecución de cada Job y los Jobs atrasados, más los trabajos de Backup.
- Los tres solo para el superadmin en Sesión `Pwa` (`403 interactive_session_required` / `403 superadmin_required`, auditados).

## Fuera de alcance
- Errores de réplica y export (E10, E11). Pantalla (0168). Métricas de OpenTelemetry (0011).

## Criterios de aceptación
```gherkin
Escenario: disco del almacén y del staging
  Dado el adaptador FileSystem y un staging con 2 subidas abiertas a las que faltan 300 MB
  Cuando el superadmin consulta /api/admin/health/storage y /api/admin/health/ingest
  Entonces obtiene totalBytes y freeBytes del almacén y del staging, committedBytes = 300 MB y openUploads con las dos

Escenario: almacén S3 sin capacidad
  Dado el adaptador S3
  Cuando el superadmin consulta /api/admin/health/storage
  Entonces blobStore tiene provider "S3" sin totalBytes ni freeBytes

Escenario: Jobs atrasados por Dispositivo
  Dado el Dispositivo "Portátil" de "lucia" con un Job atrasado desde ayer y el "Móvil" de "pablo" al día
  Cuando el superadmin consulta /api/admin/health/backup
  Entonces "Portátil" aparece primero con overdueSince, ambos con lastContactAt y la última Ejecución de cada Job, y overdueJobs = 1, sin clientPath

Escenario: trabajos de mantenimiento
  Dado una pasada fallida de RunRetention y otra correcta de AbandonInactiveRuns
  Cuando el superadmin consulta los paneles
  Entonces cada trabajo aparece con su última ejecución y su estado

Escenario: error, aviso de disco
  Dado Health:FreeSpaceWarnPercent = 10 y un almacén FileSystem simulado con el 5 % libre
  Cuando el superadmin consulta /api/admin/health/storage
  Entonces blobStore.warn es true

Escenario: permiso denegado a un admin
  Dado "marta" (admin)
  Cuando llama a cualquiera de los tres endpoints
  Entonces responde 403 superadmin_required y se audita
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Composición de cada panel con fakes; orden de los Dispositivos; permisos |
| Contrato | `GetCapacityAsync` en la suite de `IUploadStagingStore` |
| Integración | Los escenarios con PostgreSQL y FileSystem; un `IBlobStoreCapacityProbe` falso para el aviso |

## Notas de diseño
- Sin un módulo de salud nuevo: cada módulo expone su parte (decisión local, backup.md §14.2).
- Lecturas sin auditoría.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
