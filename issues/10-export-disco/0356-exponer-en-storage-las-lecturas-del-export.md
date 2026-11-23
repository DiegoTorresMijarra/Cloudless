---
id: 0356
titulo: Exponer en Storage las lecturas del export con instantánea, inventario y contenido por hash
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0019, ADR-0042]
depende_de: [0045, 0139, 0183]
estado: pendiente
---

## Contexto
Replication recorre el árbol y lee Blobs sin principal; los permisos los decide antes. Ver [storage.md §16.1](../../docs/modules/storage.md#161-lecturas-del-export).

## Alcance
- `IStorageExportReads` en `Storage.Contracts`: `BeginSnapshotAsync` (transacción `REPEATABLE READ` de solo lectura y, si se pide, `pg_export_snapshot()`), `ReadInventoryAsync` por niveles con filtro opcional (`IExportReadFilter`, que el llamante implementa con Authorization) y `OpenBlobAsync` con rangos.
- Inventario: Espacios `Active` o subárboles; Versión actual de los `File` activos; con las opciones, Versiones no actuales y de Nodos en la papelera; rutas en segmentos desde la raíz del Espacio; solo Versiones con Blob `Present`.
- Duración máxima de la instantánea (`InventoryMaxDuration`, 2 h): al vencer, error `snapshot_expired`.
- Test de arquitectura: solo `Replication.*` referencia `IStorageExportReads`.

## Fuera de alcance
- `IStorageDisasterRecovery` (0371).

## Criterios de aceptación
```gherkin
Escenario: instantánea estable
  Dada una instantánea abierta
  Cuando otra transacción crea una Versión nueva de un fichero del alcance
  Entonces el inventario de esa instantánea devuelve la Versión anterior como actual

Escenario: filtro de una carpeta sin lectura
  Dado un filtro que niega read sobre la carpeta "Privado"
  Cuando se lee el inventario
  Entonces no aparece "Privado" ni nada de su subárbol

Escenario: Versiones de Nodos en la papelera
  Dado un fichero en la papelera con dos Versiones
  Cuando se pide el inventario con IncludeTrashed e IncludeNonCurrentVersions
  Entonces aparecen sus dos Versiones con Trashed = true

Escenario: error, Blob que falta
  Dado un Blob referenciado que no está en el motor
  Cuando se abre con OpenBlobAsync
  Entonces devuelve Missing y se registra blob_missing

Escenario: permiso denegado, uso desde otro módulo
  Dado un proyecto de Backup que referencia IStorageExportReads
  Cuando corren los tests de arquitectura
  Entonces fallan
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Instantánea con escrituras concurrentes, filtro, papelera, árboles de 100 000 Nodos por niveles con PostgreSQL |
| Arquitectura | Quién referencia la fachada |

## Notas de diseño
- Recorrido por niveles como el ZIP de §12.5 de Storage, con *keyset* por (`ParentId`, `NormalizedName`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
