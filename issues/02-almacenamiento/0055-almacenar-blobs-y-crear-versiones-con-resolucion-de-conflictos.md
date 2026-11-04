---
id: 0055
titulo: Almacenar Blobs y crear Versiones con resolución de conflictos entre Dispositivos
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0012, ADR-0013, ADR-0005]
depende_de: [0046, 0052]
estado: pendiente
---

## Contexto
Núcleo de ADR-0004: el contenido se guarda una vez por hash y la Versión se crea en PostgreSQL en una transacción. Ingest (E4) llamará a esta fachada al completar una subida tus (ADR-0012) y al responder `link` en el manifiesto (ADR-0013). Decisión del usuario sobre conflictos: se guardan ambas Versiones y la actual es la de mayor `SourceMTime`. Ver [storage.md §6.5](../../docs/modules/storage.md#65-alta-de-versión-y-conflictos-entre-dispositivos).

## Alcance
- Fachada `IStorageIngestion` en `Storage.Contracts`: `IsBlobAvailableAsync`, `StoreBlobAsync` (`PutAsync` y después `RegisterAsync`; `Unavailable` si el Blob está `Deleting`; `hash_mismatch` si el contenido no coincide con el hash declarado), `CommitVersionAsync` y `GetCurrentHashAsync`.
- `CommitVersion` en una transacción, en el orden de §6.5: bloqueo del Blob, `File` por nombre (creado si no existe), `Unchanged`, política efectiva, contadores de uso (sin límite todavía: la comprobación de cuota llega en 0056), Versión e `IsCurrent`, referencia al Blob y reemplazo si el versionado está desactivado.
- Resultados de `CommitVersionAsync`: `Created`, `Unchanged`, `Superseded`, `BlobUnavailable`, `NameConflict`, `Denied` (y `QuotaExceeded` desde 0056).
- Permiso `write` sobre el padre.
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

Escenario: permiso denegado
  Dado un Dispositivo de "lucia" y una carpeta fuera de su DeviceRoot
  Cuando confirma una Versión allí
  Entonces el resultado es Denied y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `CommitVersion` con fakes: cada resultado, orden de operaciones, eventos y auditoría |
| Integración | PostgreSQL + FileSystem: deduplicación, conflictos, reemplazo, concurrencia de dos commits del mismo `File` (una sola actual), Blob en `Deleting` |

## Notas de diseño
- Las Versiones se crean en los tests de E2 con la fachada desde el harness de integración: no hay subida REST en E2 (decisión local, storage.md §9.2).
- Las Versiones no cambian el `Name` del `File` (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
