---
id: 0429
titulo: Restaurar ficheros, Versiones o carpetas sueltos desde la réplica a un Espacio
epica: E11 Réplica
tipo: feature
tamaño: M
adrs: [ADR-0045, ADR-0043, ADR-0004, ADR-0007]
depende_de: [0055, 0428]
estado: pendiente
---

## Contexto
Decisión del usuario: restaurar Nodos sueltos (fichero o carpeta perdidos en el servidor) desde la PWA a un Espacio, desde la réplica, con las reglas de autorización y cuota de restauración existentes. En la revisión del PR #23 (U3, resuelve Q132): restaura quien tenga `restore` + `read`, y el contenido siempre se descarga y descifra de la nube, nunca se reutiliza un Blob local por hash (*confused deputy*). Ver [replication-s3.md §16](../../docs/modules/replication-s3.md#16-restauración) y [storage.md §17.3](../../docs/modules/storage.md#173-restauración-desde-la-réplica).

## Alcance
- `RequestReplicaRestore` (`POST …/restores`), para cualquier usuario en Sesión `Pwa`: `items` (Nodos o Versiones de la réplica) autorizados con la regla de 0428 (`restore` + `read`, Nodos purgados con la regla conservadora, superadmin con `storage.superadmin.access`), con la regla del `404`; `destinationFolderId` con `write`; comprobación previa de tamaño (`MaxRestoreBytesPerJob`, `MaxRestoreItemsPerJob`) y de cuota del destino; `MaxQueuedRestoreJobs`.
- `ReplicaRestoreWorker` (uno a la vez): con la principal de quien lo pidió, **reautorizada** al empezar y en cada lote (si perdió el permiso, el resto queda `node_not_found`); por fichero, la Versión actual en la réplica o la indicada; **siempre** descarga y descifra de la réplica (nunca `IsBlobAvailableAsync` ni el `link` por hash) y `StoreBlobAsync` con el flujo que falla en la última lectura si el SHA-256 no coincide; si el objeto falta o no descifra y hay versionado, la última versión que descifra y da el hash (U2); `EnsureFolderPathAsync` y `CommitVersionAsync` con `Origin = ReplicaRestore`.
- Funciona también con Destinos `ReadOnly` (simulacros y réplicas de otro servidor).
- Conflictos de nombre: ` (restaurado)` y ` (restaurado n)` antes de la extensión.
- Primer `QuotaExceeded` → `CompletedWithErrors` y el resto sin restaurar en el informe; `node_in_trash` si el destino va a la papelera durante el trabajo.
- `GetReplicaRestore`, incidencias por páginas y `CancelReplicaRestore`: solo lo ven y lo cancelan **quien lo pidió** y el **superadmin** en su Sesión `Pwa`; para cualquier otro usuario, `404 restore_not_found`, sin revelar que existe (regla del `404`; [replication-s3.md §16](../../docs/modules/replication-s3.md#16-restauración); auditoría de coherencia, 2026-11-24, I14).
- Arquitectura: Replication puede usar `IStorageIngestion`; `CommitVersionRequest.Origin` aditivo.
- Auditoría `replication.replica.restore.requested` y `.finished`.

## Fuera de alcance
- PWA (0440). Restaurar por MCP (no existe).

## Criterios de aceptación
```gherkin
Escenario: fichero perdido, restaurado por su dueña
  Dado ana con restore, read y write sobre /Familia/Fotos y un fichero de esa carpeta purgado que sigue en la réplica, sin ACE propia
  Cuando ana lo restaura en /Familia/Fotos
  Entonces aparece allí con una Versión nueva cuyo contenido coincide con el original

Escenario: Blob ya presente, se descarga igual
  Dado un fichero cuyo Blob sigue en el servidor por otra Versión
  Cuando se restaura
  Entonces el contenido se descarga y descifra de la réplica y se comprueba su hash

Escenario: confused deputy
  Dado luis, que conoce el hash de un fichero ajeno presente en el servidor pero no tiene read sobre él
  Cuando pide restaurar desde la réplica un Nodo con ese hash
  Entonces 404 replica_node_not_found y no se crea nada

Escenario: permiso perdido a mitad
  Dado un trabajo de ana con dos lotes
  Cuando le quitan read sobre la carpeta tras el primer lote
  Entonces el segundo lote queda con node_not_found en el informe

Escenario: versión anterior en el proveedor
  Dado un contenedor con versionado y la versión actual de un objeto corrupta
  Cuando se restaura ese fichero
  Entonces se usa la versión anterior que descifra y da el hash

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

Escenario: permiso denegado, sin restore
  Dado un admin con write sobre el destino y read pero sin restore sobre el Nodo de la réplica
  Cuando pide su restauración
  Entonces 404 replica_node_not_found

Escenario: permiso denegado, destino sin write
  Dado ana con restore y read sobre el Nodo pero sin write sobre el destino
  Cuando pide la restauración
  Entonces se rechaza con la regla de E5: 403 si puede leer el destino, 404 node_not_found si no

Escenario: superadmin
  Cuando el superadmin restaura un Nodo ajeno purgado con ACE propia
  Entonces se restaura y se audita storage.superadmin.access

Escenario: permiso denegado, el trabajo de otro usuario
  Dado un trabajo de restauración pedido por "ana"
  Cuando "pedro" (user) consulta, lista sus incidencias o cancela ese trabajo
  Entonces recibe 404 restore_not_found y el trabajo no cambia; "ana" y el superadmin en su Sesión Pwa sí lo ven y lo pueden cancelar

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
