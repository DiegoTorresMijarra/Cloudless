---
id: 0323
titulo: Publicar los fallos de los trabajos de mantenimiento de Storage, Ingest y Backup
epica: E9 Notificaciones
tipo: feature
tamaño: S
adrs: [ADR-0038, ADR-0002]
depende_de: [0060, 0123, 0124]
estado: pendiente
---

## Contexto
Decisión del usuario: avisar al superadmin de los fallos de mantenimiento. Cada módulo guarda sus `MaintenanceRun` con estado `Failed`; falta un evento. Ver [storage.md §15.2](../../docs/modules/storage.md#152-fallos-de-mantenimiento), [ingest.md §13](../../docs/modules/ingest.md#13-ampliaciones-de-e9) y [backup.md §18](../../docs/modules/backup.md#18-ampliaciones-de-e9).

## Alcance
- `StorageMaintenanceFailed`, `IngestMaintenanceFailed` y `BackupMaintenanceFailed` `(Kind, RunId, FailedAt, ErrorCode)` en el `Contracts` de cada módulo, publicados tras guardar la fila `Failed`.
- `ErrorCode` de un catálogo estable por módulo (`blob_store_unavailable`, `database_unavailable`, `timeout`, `unexpected`), nunca el mensaje de la excepción, rutas ni nombres.

## Fuera de alcance
- El aviso (0324).

## Criterios de aceptación
```gherkin
Escenario: GC fallido
  Dado un CollectGarbage que lanza por el motor no disponible
  Cuando termina
  Entonces el MaintenanceRun queda Failed y se publica StorageMaintenanceFailed con ErrorCode blob_store_unavailable

Escenario: correcto
  Cuando un trabajo termina Succeeded
  Entonces no se publica nada

Escenario: error, la excepción tiene una ruta
  Dado un fallo de CleanStaging con "/data/staging/abc" en el mensaje
  Cuando se publica IngestMaintenanceFailed
  Entonces el evento no contiene la ruta

Escenario: permiso denegado (arquitectura)
  Dado Storage.Application referenciando Notifications.Contracts
  Cuando se ejecutan los tests de arquitectura
  Entonces fallan: el evento vive en Storage.Contracts
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Publicación por módulo y mapeo de excepciones a códigos |

## Notas de diseño
- Approvals no publica fallos de mantenimiento en el MVP (no está en el panel de salud).
- **Excepción de orden**: 0322 (número menor) depende de este issue; se implementa **antes** que 0322 (auditoría de coherencia, 2026-11-24).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
