---
id: 0426
titulo: Restaurar ficheros, Versiones o carpetas sueltos desde la réplica a un Espacio
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0043, ADR-0004, ADR-0007]
depende_de: [0055, 0425]
estado: pendiente
---

## Contexto
Decisión del usuario: restaurar Nodos sueltos (fichero o carpeta perdidos en el servidor) desde la PWA a un Espacio, desde la réplica, con las reglas de autorización y cuota de restauración existentes. Ver [replication.md §18.16](../../docs/modules/replication.md#1816-restauración) y [storage.md §17.3](../../docs/modules/storage.md#173-restauración-desde-la-réplica).

## Alcance
- `RequestReplicaRestore` (`POST …/restores`): `items` (Nodos o Versiones de la réplica) y `destinationFolderId`; comprobación previa de tamaño (`MaxRestoreBytesPerJob`, `MaxRestoreItemsPerJob`) y de cuota del destino; `MaxQueuedRestoreJobs`.
- `ReplicaRestoreWorker` (uno a la vez): con la principal del superadmin (comprobada al empezar y en cada lote); por fichero, la Versión actual en la réplica o la indicada; `IsBlobAvailableAsync` evita descargar lo que ya está; si no, descarga, descifra y `StoreBlobAsync` con el flujo que falla en la última lectura si el SHA-256 no coincide; `EnsureFolderPathAsync` y `CommitVersionAsync` con `Origin = ReplicaRestore`.
- Conflictos de nombre: ` (restaurado)` y ` (restaurado n)` antes de la extensión.
- Primer `QuotaExceeded` → `CompletedWithErrors` y el resto sin restaurar en el informe; `node_in_trash` si el destino va a la papelera durante el trabajo.
- `GetReplicaRestore`, incidencias por páginas y `CancelReplicaRestore`.
- Arquitectura: Replication puede usar `IStorageIngestion`; `CommitVersionRequest.Origin` aditivo.
- Auditoría `replication.replica.restore.requested` y `.finished`.

## Fuera de alcance
- PWA (0436). Restaurar por MCP (no existe).

## Criterios de aceptación
```gherkin
Escenario: fichero perdido
  Dado un fichero purgado en el servidor que sigue en la réplica
  Cuando el superadmin lo restaura en /Familia/Recuperados
  Entonces aparece allí con una Versión nueva cuyo contenido coincide con el original

Escenario: Blob ya presente
  Dado un fichero cuyo Blob sigue en el servidor por otra Versión
  Cuando se restaura
  Entonces no se descarga nada del proveedor

Escenario: carpeta con conflicto
  Dado /Familia/Fotos existente y la carpeta Fotos de la réplica
  Cuando se restaura en /Familia
  Entonces se crea /Familia/Fotos (restaurado) con su subárbol

Escenario: cuota
  Dado un Espacio destino con 1 GiB libre
  Cuando se pide restaurar 5 GiB
  Entonces 400 quota_exceeded y no empieza nada

Escenario: contenido manipulado
  Dado un objeto remoto que descifra con un SHA-256 distinto del esperado
  Cuando se restaura
  Entonces ese fichero no se crea, la incidencia es blob_hash_mismatch y el Blob no queda Present

Escenario: permiso denegado
  Dado un admin con write sobre el destino
  Cuando pide una restauración desde la réplica
  Entonces 403 superadmin_required

Escenario: destino inexistente
  Cuando el destino no es una carpeta Active
  Entonces 404 node_not_found
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Permisos, límites, conflictos de nombre |
| Integración | Trabajo completo con PostgreSQL, el motor S3 local y Storage real; cuota; objeto manipulado |

## Notas de diseño
- Las Versiones restauradas son nuevas: no se reescribe la historia (ADR-0045).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
