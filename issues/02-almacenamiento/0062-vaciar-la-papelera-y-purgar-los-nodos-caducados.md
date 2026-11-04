---
id: 0062
titulo: Vaciar la papelera y purgar los Nodos caducados con sus Versiones
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0007, ADR-0006]
depende_de: [0060, 0061]
estado: pendiente
---

## Contexto
Decisión del usuario: papelera de 30 días por defecto; las Versiones de Nodos en papelera se purgan al vaciarla (o caducar), no antes. La purga libera cuota y deja los Blobs al GC. Ver [storage.md §6.7](../../docs/modules/storage.md#67-papelera-y-restauración).

## Alcance
- `PurgeTrashedNode` (`DELETE /api/trash/{nodeId}` con `confirm`), permiso `delete`; `409 not_in_trash`, `409 not_a_trash_root`, `409 confirmation_required`.
- `EmptyTrash` (`POST /api/spaces/{id}/trash/empty` con `confirm`), permiso `admin` sobre el Nodo raíz.
- `PurgeExpiredTrash`: trabajo diario registrado en la infraestructura de 0060; raíces con `TrashedAt + TrashDays < ahora`.
- Bloqueos de storage.md §6.4; el primer lote marca `PurgeStartedAt` en la raíz y la raíz se borra en el último; `RestoreFromTrash` sobre una raíz con `PurgeStartedAt` responde `409 purge_in_progress` (0061 se amplía con este error).
- Purga de **todo** el subárbol por `NodeClosure`, de las hojas a la raíz, incluidas las raíces de papelera anidadas (sin Nodos huérfanos). El primer lote bloquea el subárbol entero y los siguientes solo la raíz y las filas del lote. Orden global de bloqueos: Nodos, después Blobs en orden de hash y después contadores.
- Purga por lotes con `PurgeTrashedSubtreeAsync`: Versiones, `RemoveReferenceAsync`, descuento de cuota, `NodeClosure` y Nodos.
- Eventos `NodePurged` y `FileVersionPurged` (motivo `Trash`); auditoría `storage.node.purged`, `storage.trash.emptied` y `storage.trash.expired` (agregada).

## Fuera de alcance
- Borrado de los Blobs (GC, 0063).

## Criterios de aceptación
```gherkin
Escenario: caducidad
  Dado un Espacio con TrashDays 30 y "Fotos" en la papelera hace 31 días con Versiones de 50 MB
  Cuando se ejecuta PurgeExpiredTrash
  Entonces "Fotos" y sus descendientes desaparecen, sus Versiones se borran, el uso baja 50 MB y se audita storage.trash.expired

Escenario: aún no caducado
  Dado "Docs" en la papelera hace 29 días
  Cuando se ejecuta PurgeExpiredTrash
  Entonces "Docs" sigue en la papelera

Escenario: vaciar la papelera
  Dado tres raíces en la papelera
  Cuando "lucia" llama a POST /api/spaces/{id}/trash/empty con confirm true
  Entonces responde 200 con purgedRoots 3 y se audita storage.trash.emptied

Escenario: sin confirmación
  Dado una raíz en la papelera
  Cuando se llama a DELETE /api/trash/{nodeId} sin confirm
  Entonces responde 409 confirmation_required

Escenario: purgar algo que no está en la papelera
  Dado un Nodo activo
  Cuando se llama a DELETE /api/trash/{nodeId} con confirm true
  Entonces responde 409 not_in_trash

Escenario: permiso denegado
  Dado un Token de "lucia" con ScopeActions ["read", "delete"]
  Cuando llama a POST /api/spaces/{id}/trash/empty
  Entonces responde 403 node_action_denied y se audita storage.access.denied

Escenario: purga grande interrumpida
  Dado una raíz de papelera con 20.000 Nodos y el proceso se detiene a mitad
  Cuando se vuelve a ejecutar PurgeExpiredTrash
  Entonces termina la purga sin errores y los contadores cuadran con RecomputeUsage

Escenario: restaurar durante la purga
  Dado una purga de "Fotos" que ha procesado su primer lote
  Cuando "lucia" llama a POST /api/trash/{Fotos}/restore
  Entonces responde 409 purge_in_progress y la purga termina sin dejar Nodos huérfanos

Escenario: restaurar y purgar a la vez
  Dado "Docs" en la papelera
  Cuando llegan a la vez la restauración y DELETE /api/trash/{Docs} con confirm true
  Entonces una de las dos gana entera: o "Docs" queda activa con todas sus Versiones, o desaparece entera; nunca a medias

Escenario: raíces de papelera anidadas
  Dado /A/B, con B enviada a la papelera y después A
  Cuando se purga A
  Entonces desaparecen A, B y todos sus descendientes, y B ya no aparece en la papelera

Escenario: purga contra alta de Versión sobre el mismo Blob
  Dado "Fotos" en la papelera con una Versión de Blob H, y un alta de Versión de otro fichero con H en una carpeta activa
  Cuando ambas transacciones se cruzan (gancho de 0044)
  Entonces ninguna termina en 500: las dos terminan, en un orden u otro, y RefCount de H es correcto tras el mark
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: confirmación, permisos, auditoría |
| Integración | Purga por lotes con PostgreSQL, reanudación tras interrupción, contadores |

## Notas de diseño
- `EmptyTrash` exige `admin` sobre la raíz del Espacio (decisión local, storage.md §5.2).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
