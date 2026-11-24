---
id: 0322
titulo: Detectar el disco del almacén de Blobs y del staging casi lleno y publicar eventos con histéresis
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0005, ADR-0038]
depende_de: [0150, 0323]
estado: pendiente
---

## Contexto
Decisión del usuario: avisar al superadmin del disco del almacén o del staging casi lleno. El panel de salud (0150) ya calcula los avisos; faltan el trabajo periódico y el evento. Ver [storage.md §15.1](../../docs/modules/storage.md#151-disco-del-almacén-casi-lleno) e [ingest.md §13](../../docs/modules/ingest.md#13-ampliaciones-de-e9).

## Alcance
- Storage: `CheckBlobStoreCapacity` (cada 15 min) con `CapacityAlertState`; publica `BlobStoreCapacityLow` al abrir un episodio (libre < 10 %); lo cierra al superar el 15 %.
- Ingest: `CheckStagingCapacity` con `IngestCapacityAlertState`; publica `StagingCapacityLow` con la regla `warn` del panel; cierra al superar tres veces `StagingMinFreeBytes`.
- Con el motor S3 (sonda nula) no hay evento.

## Fuera de alcance
- El aviso al superadmin (0324).

## Criterios de aceptación
```gherkin
Escenario: abre un episodio
  Dado un almacén FileSystem con el 8 % libre y sin episodio
  Cuando corre CheckBlobStoreCapacity
  Entonces se publica BlobStoreCapacityLow una vez

Escenario: histéresis
  Dado un episodio abierto
  Cuando el libre oscila entre el 9 % y el 12 %
  Entonces no se publica otra vez; al pasar del 15 % se cierra y al volver bajo el 10 % se publica de nuevo

Escenario: motor S3
  Dado el adaptador S3 (sonda nula)
  Cuando corre el trabajo
  Entonces no publica nada ni falla

Escenario: permiso denegado, lanzar el trabajo a mano
  Dado "marta" (admin)
  Cuando pide POST /api/admin/storage/maintenance/capacity
  Entonces responde 403

Escenario: error, la sonda falla
  Cuando DriveInfo lanza una excepción
  Entonces el trabajo registra el fallo, no cambia el episodio y publica StorageMaintenanceFailed (0323)
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Histéresis con una sonda falsa (tabla de secuencias) |
| Integración | Estado del episodio con PostgreSQL y reinicio |

## Notas de diseño
- Umbrales del panel de salud (`Health:FreeSpaceWarnPercent`); los márgenes de cierre son decisión local.
- **Excepción de orden** (auditoría de coherencia, 2026-11-24): depende de 0323, que tiene número mayor porque su escenario de fallo publica `StorageMaintenanceFailed`; se implementa **0323 antes que 0322**. Documentada en `issues/README.md` y en `checks.md`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
