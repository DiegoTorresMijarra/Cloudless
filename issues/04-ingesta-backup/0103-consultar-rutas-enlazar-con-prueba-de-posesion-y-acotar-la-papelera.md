---
id: 0103
titulo: Consultar Versiones por ruta, enlazar con prueba de posesión y acotar la papelera a un subárbol
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0007, ADR-0013, ADR-0026]
depende_de: [0052, 0055, 0061]
estado: pendiente
---

## Contexto
El manifiesto necesita saber, para una ruta relativa a un origen, si el `File` existe y qué hash tiene su Versión actual (`unchanged`), y si un Blob se puede enlazar (`link`). Los borrados de `DeleteMode = propagate` solo pueden tocar `File` bajo el origen del Job. Además, para que un Dispositivo no obtenga el contenido de otro usuario conociendo solo su hash, `link` exige que el usuario ya tenga una Versión con ese Blob (decisión del usuario en [Q71](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; [ADR-0026](../../docs/adr/0026-link-solo-con-prueba-de-posesion.md)). Ver [storage.md §3.3](../../docs/modules/storage.md#33-fachadas-públicas-devicecloudstoragecontracts) y [backup.md §10](../../docs/modules/backup.md#10-seguridad).

## Alcance
- `GetCurrentFilesAsync(baseNodeId, relativePaths)` (como mucho 1000 rutas): resuelve cada ruta por `NormalizedName` desde el Nodo base, solo Nodos activos, en una lectura sin bloqueos; devuelve `Missing`, `File(NodeId, Sha256, Size, SourceMTime)` o `NotAFile(Kind)`.
- `IsBlobLinkableAsync(sha256, userId)`: el Blob está `Present` **y** existe alguna `FileVersion` con ese `BlobHash` y `UploadedByUserId = userId` (actual, anterior o en la papelera). Índice (`BlobHash`, `UploadedByUserId`) en `FileVersion`.
- `TrashFileUnderAsync(principal, fileNodeId, ancestorNodeId)`: autoriza `delete`; con el protocolo de bloqueo de storage.md §6.4 comprueba **bajo el bloqueo** que el Nodo es un `File` activo y que `ancestorNodeId` es su ancestro; resultados `Trashed`, `NotFound`, `NotAFile`, `OutsideAncestor`, `AlreadyInTrash`, `Denied`, `Busy`. Mismos eventos y auditoría que `TrashNode`.
- `CountActiveFilesUnderAsync(nodeId)`.
- `ValidateName(name)`: las reglas de nombres de storage.md §2.3 para otros módulos (`Ok(NormalizedName)` o `Invalid(reason)`).

## Fuera de alcance
- Clasificación del manifiesto (0112) y propagación de borrados (0120).

## Criterios de aceptación
```gherkin
Escenario: Versión actual por ruta
  Dado el origen "DCIM" con "2026/a.jpg" de hash H1
  Cuando se llama a GetCurrentFilesAsync con ["2026/a.jpg", "2026/b.jpg", "2026"]
  Entonces devuelve File con H1, Missing y NotAFile(Folder)

Escenario: la ruta se compara normalizada
  Dado "2026/Foto.jpg" en el origen
  Cuando se consulta "2026/FOTO.jpg"
  Entonces devuelve el File "Foto.jpg"

Escenario: enlazar un Blob propio
  Dado un Blob H Present con una Versión subida por "lucia" desde su PC
  Cuando se llama a IsBlobLinkableAsync con H y "lucia"
  Entonces devuelve true

Escenario: no se enlaza el Blob de otro usuario (Q71)
  Dado un Blob H Present con Versiones solo de "pablo"
  Cuando se llama a IsBlobLinkableAsync con H y "lucia"
  Entonces devuelve false

Escenario: Blob que el GC está borrando
  Dado un Blob H en estado Deleting
  Cuando se llama a IsBlobLinkableAsync con H y "lucia"
  Entonces devuelve false

Escenario: papelera acotada al origen
  Dado "DCIM/a.jpg" activo
  Cuando se llama a TrashFileUnderAsync con "a.jpg" y el Nodo "DCIM"
  Entonces el resultado es Trashed y se audita storage.node.trashed

Escenario: error, el Nodo ya no está bajo el origen
  Dado "DCIM/a.jpg" que el usuario mueve a "Otros" con MoveNode mientras TrashFileUnderAsync espera el bloqueo (gancho de pausa)
  Cuando TrashFileUnderAsync obtiene el bloqueo
  Entonces el resultado es OutsideAncestor y "a.jpg" sigue activo en "Otros"

Escenario: error, una carpeta no se borra así
  Dado la carpeta "DCIM/2026"
  Cuando se llama a TrashFileUnderAsync con ella
  Entonces el resultado es NotAFile

Escenario: contar los ficheros activos bajo un Nodo
  Dado una carpeta con 3 ficheros activos, 1 en la papelera y una subcarpeta con 2 ficheros activos
  Cuando se llama a CountActiveFilesUnderAsync de la carpeta
  Entonces devuelve 5 (solo File activos, sin papelera ni carpetas) y 0 para una carpeta vacía

Escenario: error, contar bajo un Nodo inexistente
  Cuando se llama a CountActiveFilesUnderAsync con un Nodo que no existe
  Entonces devuelve 0 y no lanza excepción ni toma bloqueos

Escenario: nombre inválido
  Dado el nombre ".."
  Cuando se llama a ValidateName
  Entonces devuelve Invalid

Escenario: permiso denegado al borrar fuera del alcance
  Dado un Dispositivo de "lucia" y un File de una carpeta fuera de sus DeviceRoot
  Cuando llama a TrashFileUnderAsync con ese File y su carpeta
  Entonces el resultado es Denied y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada operación con fakes: resultados y autorización |
| Integración | PostgreSQL: resolución de 1000 rutas en una consulta; índice de la prueba de posesión; `TrashFileUnderAsync` contra un `MoveNode` concurrente y contra un `CommitVersion` del mismo `File` (sin `500`, sin Nodo activo bajo un padre en la papelera) |

## Notas de diseño
- La prueba de posesión es la decisión de Q71 (ADR-0026): el almacenamiento sigue deduplicando (si el contenido se sube, `StoreBlobAsync` devuelve `AlreadyPresent`); solo cambia que hay que transferir los bytes.
- `GetCurrentFilesAsync` es una instantánea: el alta de la Versión vuelve a comprobarlo todo bajo bloqueo (storage.md §6.5).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
