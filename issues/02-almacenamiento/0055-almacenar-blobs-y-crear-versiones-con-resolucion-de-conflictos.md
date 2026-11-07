---
id: 0055
titulo: Almacenar Blobs y crear Versiones con resolución de conflictos entre Dispositivos
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0012, ADR-0013, ADR-0005]
depende_de: [0046, 0052, 0054]
estado: pendiente
---

## Contexto
Núcleo de ADR-0004: el contenido se guarda una vez por hash y la Versión se crea en PostgreSQL en una transacción. Ingest (E4) llamará a esta fachada al completar una subida tus (ADR-0012) y al responder `link` en el manifiesto (ADR-0013). Decisión del usuario sobre conflictos: se guardan ambas Versiones y la actual es la de mayor `SourceMTime`. Ver [storage.md §6.5](../../docs/modules/storage.md#65-alta-de-versión-y-conflictos-entre-dispositivos).

## Alcance
- Fachada `IStorageIngestion` en `Storage.Contracts`: `IsBlobAvailableAsync`, `StoreBlobAsync` (reserva `ReserveAsync` **antes** del `PutAsync` y confirmación `ConfirmAsync` después, storage.md §6.5; `AlreadyPresent` sin subir si ya está `Present`; `Unavailable` reintentable si el Blob está `Deleting` o la confirmación no encuentra la reserva; `hash_mismatch` si el contenido no coincide con el hash declarado), `CommitVersionAsync` y `GetCurrentHashAsync`.
- `CommitVersion` en una transacción con el **orden global de bloqueos** de storage.md §6.4 y §6.5: primero los Nodos (padre `FOR SHARE` y `File` `FOR UPDATE` con `LockNodesInOrderAsync`, en orden de `Id`, revalidando bajo el bloqueo), después el Blob (debe estar `Present`; con reemplazo, ambos Blobs en orden de hash) y por último los contadores. El `File` nuevo se crea en un *savepoint*; si otro commit lo creó a la vez, se reintenta la búsqueda en lugar de devolver `NameConflict`. Después: `Unchanged` (mismo Blob que la actual o mismo (`BlobHash`, `SourceMTime`) que cualquier Versión), política efectiva, contadores de uso con delta neto según storage.md §2.6, también con dos autores (sin límite todavía: la comprobación de cuota llega en 0056), Versión e `IsCurrent`, referencia al Blob y reemplazo si el versionado está desactivado.
- Resultados de `CommitVersionAsync`: `Created`, `Unchanged`, `Superseded`, `BlobUnavailable`, `NameConflict`, `NodeInTrash`, `Denied`, `Busy` (y `QuotaExceeded` desde 0056).
- Permiso `write` sobre el padre.
- Si `IStorageUnitOfWork` agota los reintentos (0044), la fachada devuelve `Busy` (reintentable).
- Eventos `FileVersionCreated` y `FileVersionPurged` (motivo `Replaced`); auditoría `storage.version.created`.

## Fuera de alcance
- Cuotas (0056). Descarga y listado de Versiones (0057). Sesiones tus y manifiestos (E4). Miniaturas (0066).

## Criterios de aceptación
```gherkin
Escenario: primera Versión
  Dado la carpeta "Móvil/DCIM" y un Blob H registrado con StoreBlobAsync
  Cuando el Dispositivo confirma "a.jpg" con H y SourceMTime 10:00
  Entonces existe el File "a.jpg" con una Versión actual, RefCount de H es 1 y se audita storage.version.created

Escenario: deduplicación
  Dado el Blob H ya presente por otra Versión
  Cuando se confirma "b.jpg" con H sin volver a subirlo
  Entonces se crea la Versión, el motor sigue teniendo un único objeto H y el uso del Espacio suma el tamaño de ambas Versiones

Escenario: dos Dispositivos con versiones distintas
  Dado "doc.txt" con Versión actual del "PC" a las 10:00
  Cuando el "Móvil" confirma otra versión de "doc.txt" con SourceMTime 09:00
  Entonces hay dos Versiones y la actual sigue siendo la del "PC"

Escenario: sin cambios
  Dado "doc.txt" con Versión actual de Blob H
  Cuando se confirma de nuevo con H
  Entonces el resultado es Unchanged y no hay Versión nueva

Escenario: versionado desactivado
  Dado un Espacio con versionado desactivado y "doc.txt" con Versión actual de Blob H1
  Cuando se confirma una versión más reciente con H2
  Entonces "doc.txt" tiene una sola Versión (H2), H1 queda sin referencias y el uso descuenta su tamaño

Escenario: Blob que el GC está borrando
  Dado un Blob H en estado Deleting
  Cuando se confirma una Versión con H
  Entonces el resultado es BlobUnavailable y no se crea nada

Escenario: hash que no coincide
  Dado un contenido cuyo SHA-256 no es el declarado
  Cuando se llama a StoreBlobAsync
  Entonces falla con hash_mismatch y no se registra el Blob

Escenario: nombre ocupado por una carpeta
  Dado una carpeta "a.jpg"
  Cuando se confirma un fichero "a.jpg" en el mismo padre
  Entonces el resultado es NameConflict

Escenario: dos commits crean a la vez el mismo File nuevo
  Dado la carpeta "Docs" sin "nota.txt"
  Cuando dos Dispositivos confirman a la vez "nota.txt" con Blobs distintos
  Entonces existe un único File "nota.txt" con dos Versiones, una sola actual, y ningún commit devuelve NameConflict

Escenario: reintento tras perder la respuesta
  Dado "doc.txt" con una Versión no actual de Blob H y SourceMTime 09:00
  Cuando se confirma otra vez H con SourceMTime 09:00
  Entonces el resultado es Unchanged y el uso no cambia

Escenario: alta bajo una carpeta que se envía a la papelera a la vez
  Dado una Ejecución que confirma "Móvil/DCIM/a.jpg" mientras otra transacción envía "DCIM" a la papelera con el protocolo completo de 0044 desde el harness (LockTreeAsync, LockSubtreeForUpdateAsync y después TrashSubtreeAsync), con el gancho de pausa de 0044
  Cuando ambas terminan
  Entonces o "a.jpg" queda también en la papelera, o el commit devuelve node_in_trash; nunca queda un Nodo activo bajo "DCIM" en la papelera

Escenario: el GC empieza a borrar el Blob durante la subida
  Dado una reserva Pending del Blob H y un PUT en curso
  Cuando la fila de H pasa a Deleting antes de la confirmación (forzado desde el harness)
  Entonces StoreBlobAsync devuelve Unavailable y no queda ninguna fila Present de H

Escenario: permiso denegado
  Dado un Dispositivo de "lucia" con su DeviceRoot (0054) y una carpeta fuera de él
  Cuando confirma una Versión allí
  Entonces el resultado es Denied y se audita storage.access.denied

Escenario: alta de Versión contra papelera con Id(File) menor que Id(padre)
  Dado "DCIM" creada después de mover a ella el File existente "a.jpg" con INodeRepository.MoveAsync de 0044 desde el harness (Id(a.jpg) < Id(DCIM))
  Cuando se confirma una Versión nueva de "a.jpg" mientras otra transacción envía "DCIM" a la papelera con el protocolo completo de 0044
  Entonces ninguna transacción termina en 500 ni queda abortada sin reintento: o la Versión se crea y queda en la papelera con "a.jpg", o el commit devuelve node_in_trash
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `CommitVersion` con fakes: cada resultado, orden de operaciones, eventos y auditoría |
| Integración | PostgreSQL + FileSystem: deduplicación, conflictos, reemplazo, concurrencia de dos commits del mismo `File` (una sola actual), Blob en `Deleting` |

## Notas de diseño
- Las Versiones se crean en los tests de E2 con la fachada desde el harness de integración: no hay subida REST en E2 (decisión local, storage.md §9.2).
- Las Versiones no cambian el `Name` del `File` (decisión local).
- **Cambio de E5** (decisión del usuario D5, 2026-11-07, revisión del PR #12; [storage.md §12.6](../../docs/modules/storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas)): todo `CommitVersion` sobre un `File` **existente** exige también `write` sobre ese `File`, autorizado bajo su bloqueo, además de `write` sobre el padre. Si este issue se implementa después de E5 hay que incluirlo; si se implementó antes, lo añade [0145](../05-pwa/0145-resolver-conflictos-de-nombre-al-crear-versiones-y-consultar-rutas.md) con este escenario:
  `Dado un File "a.txt" con una ACE Deny = write de "pablo" sobre el fichero y Allow = write sobre su carpeta; Cuando se confirma una Versión de "a.txt" con el principal de "pablo"; Entonces el resultado es Denied y no se crea ninguna Versión`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
