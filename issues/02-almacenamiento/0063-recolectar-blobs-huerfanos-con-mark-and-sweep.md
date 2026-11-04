---
id: 0063
titulo: Recolectar Blobs huérfanos con mark and sweep y periodo de gracia
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0005, ADR-0006]
depende_de: [0060, 0062]
estado: pendiente
---

## Contexto
ADR-0004 exige un GC de Blobs con periodo de gracia y advierte del riesgo de perder datos. Decisión del usuario: mark and sweep que recalcula las referencias desde `FileVersion` (no se fía solo de `RefCount`), marca los huérfanos con fecha y los borra tras la gracia (7 días por defecto, configurable). Ver [storage.md §6.9](../../docs/modules/storage.md#69-gc-de-blobs-mark-and-sweep).

## Alcance
- Operaciones de GC de `IBlobIndex`: `CountReferencesAsync`, `MarkAsync`, `ListSweepCandidatesAsync`, `TryBeginDeleteAsync` (bloqueo de la fila, recuento bajo bloqueo, `Deleting`), `CompleteDeleteAsync`, `RecordStraysAsync`, `TryClaimStrayAsync`; tabla `StrayObject`.
- Caso de uso `CollectGarbage`: mark (corrige `RefCount` y registra la deriva), sweep de huérfanos `Present` pasada la gracia (los `Pending` nunca son candidatos), reservas `Pending` abandonadas (`TryBeginDeleteAbandonedAsync`), detección y borrado de objetos sueltos con `IBlobStore.ListAsync` (un hash con fila `Pending` no es suelto).
- Retomar **borrados estancados**: toda fila `Deleting` con `DeletingSince <= ahora - BlobGcResumeAfter`, venga del sweep, de una reserva abandonada o de un objeto suelto (`ListStalledDeletionsAsync`), repite `DeleteAsync` y `CompleteDeleteAsync`.
- `MarkAsync` no marca filas `Pending`; las transacciones de mark y sweep bloquean Blobs en orden de hash y pueden solaparse con retención y purga (orden global y reintento de 0044).
- Invariante y razonamiento de storage.md §6.9 ("Por qué no pierde datos"), incluida la reserva antes del PUT de 0045/0055.
- Punto de extensión `IBlobHoldProvider` en `Storage.Contracts` (sin implementaciones en E2; E10/E11 lo implementan si necesitan retener Blobs: decisión del usuario en [Q45](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).
- Registro del trabajo en la infraestructura de 0060 (diario, después de retención y papelera) y tipo `gc` (`POST /api/admin/storage/maintenance/gc`).
- Auditoría `storage.gc.completed` con estadísticas (marcados, desmarcados, borrados, bytes, sueltos, deriva).

## Fuera de alcance
- Test de propiedades con concurrencia (0064). Referencias de miniaturas (las añade 0066).

## Criterios de aceptación
```gherkin
Escenario: un huérfano se borra pasada la gracia
  Dado un Blob sin referencias porque su Versión fue reemplazada en un Espacio con el versionado desactivado
  Cuando se ejecuta CollectGarbage hoy y de nuevo 8 días después
  Entonces la primera vez queda marcado con OrphanedAt y la segunda se borra del motor y del índice

Escenario: dentro de la gracia no se borra
  Dado un Blob marcado hace 6 días
  Cuando se ejecuta CollectGarbage
  Entonces sigue en el motor y en el índice

Escenario: re-referenciado durante la gracia
  Dado un Blob marcado hace 3 días
  Cuando se confirma una Versión que lo usa (deduplicación) y pasan 5 días más
  Entonces CollectGarbage lo desmarca y no lo borra

Escenario: RefCount incorrecto
  Dado un Blob con RefCount 0 alterado a mano pero con una FileVersion que lo usa
  Cuando se ejecuta CollectGarbage
  Entonces no se marca, RefCount vuelve a 1 y la deriva queda en las estadísticas

Escenario: objeto suelto
  Dado un objeto en el motor sin fila en el índice
  Cuando se ejecuta CollectGarbage hoy y 8 días después
  Entonces la primera vez se anota en StrayObject y la segunda se borra

Escenario: objeto suelto que se registra a tiempo
  Dado un objeto suelto anotado hace 8 días
  Cuando, justo antes del sweep, StoreBlobAsync reserva su fila (Pending)
  Entonces el GC no lo borra

Escenario: lanzamiento manual denegado
  Dado un admin
  Cuando llama a POST /api/admin/storage/maintenance/gc
  Entonces responde 403 y se audita storage.access.denied

Escenario: el motor falla al borrar
  Dado un IBlobStore que falla en DeleteAsync
  Cuando se ejecuta el sweep
  Entonces la fila queda en Deleting, la siguiente pasada reintenta el borrado y ninguna Versión puede referenciar ese Blob mientras tanto

Escenario: el sweep no ve reservas en curso
  Dado una reserva Pending del Blob H hace 1 hora y su objeto ya subido
  Cuando se ejecuta CollectGarbage pasada la gracia de otros Blobs
  Entonces H no se marca, no se considera suelto y no se borra

Escenario: reserva abandonada
  Dado una reserva Pending del Blob H con ReservedAt hace 8 días
  Cuando se ejecuta CollectGarbage
  Entonces el objeto y la fila de H se borran, y una ConfirmAsync tardía de H devuelve Unavailable

Escenario: caída entre la marca Deleting y CompleteDeleteAsync
  Dado una fila Deleting con DeletingSince hace 2 horas, dejada por un proceso caído en cada una de las tres vías (sweep, reserva abandonada y objeto suelto)
  Cuando se ejecuta CollectGarbage
  Entonces el objeto y la fila se borran en las tres, y una ReserveAsync posterior del mismo hash vuelve a funcionar

Escenario: retención, purga y mark solapados
  Dado RunRetention, PurgeExpiredTrash y CollectGarbage ejecutándose a la vez sobre Versiones que comparten Blobs
  Cuando terminan
  Entonces ninguno falla con 500 ni deja la pasada a medias: cualquier 40P01 se reintenta y los contadores cuadran con RecomputeUsage
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `CollectGarbage` con fakes y reloj controlado: marca, gracia, desmarcado, sueltos, fallos del motor |
| Integración | GC completo con PostgreSQL + FileSystem y `FakeTimeProvider` |

## Notas de diseño
- El GC no se fía de `RefCount`: lo corrige.
- `ListAsync` sin paginación (ADR-0005); si el motor tiene millones de objetos, ver P2 de 0001 y [Q46](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta: se mantiene la propuesta hasta que S1 concluya).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
