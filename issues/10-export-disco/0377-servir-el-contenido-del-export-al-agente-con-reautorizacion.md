---
id: 0377
titulo: Servir el contenido del export al agente con reautorización, límites y auditoría agregada
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0041, ADR-0032]
depende_de: [0367, 0376]
estado: pendiente
---

## Contexto
Cada descarga vuelve a autorizar: un usuario que pierde `read` a mitad deja de recibir contenido. Ver [replication.md §10.2](../../docs/modules/replication.md#102-protocolo-del-agente-sesión-device).

## Alcance
- `GET /api/replication/device/runs/{id}/content/{versionId}` con `Range` y `ETag`: Destino del Dispositivo, Ejecución activa, Versión en el inventario (`404 content_not_in_inventory`), `AuthorizeAsUserAsync(read | history)` ahora (`404 version_not_found`), `OpenBlobAsync`.
- Partición `ExportContentRequestsPerMinute` (600) del limitador de 0126 y `MaxConcurrentExportDownloadsPerDevice` (4); publicados en `GET /api/backup/protocol` (`limits`).
- El contenido pasa por el **mismo `IExportThrottle` de la instancia** que el export del servidor (0367): los bytes de todos los PCs y del servidor suman en un único cubo, que baja de velocidad mientras haya backups en `Uploading`.
- `POST …/complete` con recuentos, verificación y espacio libre; estado final y evento `ExportRunFinished`.
- Auditoría `replication.export.content_read` agregada por Ejecución y ventana; `replication.access.denied` agregada.

## Fuera de alcance
- El agente (0381).

## Criterios de aceptación
```gherkin
Escenario: descarga reanudable
  Cuando el agente pide una Versión del inventario con Range bytes=1048576-
  Entonces recibe 206 con el ETag sha256 de la Versión

Escenario: pérdida de lectura a mitad
  Dado que el propietario quita la ACE de "ana" sobre "Familia" durante la Ejecución
  Cuando el agente pide un fichero de "Familia"
  Entonces 404 version_not_found

Escenario: permiso denegado, fuera del inventario
  Cuando el agente pide una Versión legible que no está en el inventario de la Ejecución
  Entonces 404 content_not_in_inventory y se audita replication.access.denied

Escenario: límites
  Cuando el agente abre una quinta descarga a la vez
  Entonces 429 too_many_downloads con Retry-After

Escenario: limitador único
  Dados dos PCs descargando y un export del servidor a la vez, sin backups en curso
  Cuando se mide el total leído del almacén de Blobs
  Entonces no supera MaxReadBytesPerSecond, y baja a ThrottledReadBytesPerSecond en cuanto empieza un backup en Uploading

Escenario: error, Ejecución cancelada desde la PWA
  Cuando el agente pide contenido de una Ejecución Cancelled
  Entonces 409 export_run_not_active
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Contenido con `Range`, pérdida de lectura, inventario, límites y auditoría agregada con Sesiones `Device` reales |

## Notas de diseño
- Límites: **propuestas locales**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
