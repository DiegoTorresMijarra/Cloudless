---
id: 0061
titulo: Enviar Nodos a la papelera, listarla y restaurar sus elementos
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0007, ADR-0013]
depende_de: [0053, 0055]
estado: pendiente
---

## Contexto
La papelera es el estado de un Nodo borrado lógicamente (glosario); las Versiones de Nodos en la papelera no se purgan por retención y siguen contando para la cuota. E4 la usará con `DeleteMode = propagate` (ADR-0013). Ver [storage.md §6.7](../../docs/modules/storage.md#67-papelera-y-restauración).

## Alcance
- `TrashNode` (`DELETE /api/nodes/{id}`): raíz de papelera y subárbol activo con el mismo `TrashRootId`; permiso `delete`.
- `ListTrash` (`GET /api/spaces/{id}/trash`): raíces con ruta original, autor, fecha, tamaño y caducidad; filtrado por `read` de cada entrada.
- `RestoreFromTrash` (`POST /api/trash/{nodeId}/restore`, `newName` opcional): permisos `restore` sobre el Nodo y `write` sobre el padre original.
- Errores: `node_in_trash`, `root_node_immutable`, `not_in_trash`, `not_a_trash_root`, `parent_in_trash`, `name_conflict`, `invalid_name`.
- Fachada `IStorageIngestion.TrashAsync`.
- Eventos `NodeTrashed` y `NodeRestored`; auditoría `storage.node.trashed` y `storage.node.restored`.

## Fuera de alcance
- Vaciar, purgar y caducar (0062). Restaurar a otro destino distinto del padre original (no en E2).

## Criterios de aceptación
```gherkin
Escenario: enviar una carpeta a la papelera
  Dado /Fotos/2026 con 3 ficheros
  Cuando "lucia" llama a DELETE /api/nodes/{Fotos}
  Entonces responde 200 con nodeCount 5, la papelera del Espacio lista solo "Fotos" con su caducidad y el uso no cambia

Escenario: el nombre queda libre
  Dado "Fotos" en la papelera
  Cuando se crea otra carpeta "Fotos" en el mismo padre
  Entonces responde 201

Escenario: restaurar
  Dado "Fotos" en la papelera y su padre activo
  Cuando "lucia" llama a POST /api/trash/{Fotos}/restore
  Entonces "Fotos" y sus descendientes vuelven a estar activos con sus Versiones y se audita storage.node.restored

Escenario: restaurar con el nombre ocupado
  Dado "Fotos" en la papelera y otra "Fotos" activa
  Cuando se restaura sin newName
  Entonces responde 409 name_conflict, y con newName "Fotos (restaurada)" responde 204

Escenario: padre en la papelera
  Dado /A/B, con B enviada a la papelera y después A
  Cuando se restaura B
  Entonces responde 409 parent_in_trash

Escenario: restaurar un elemento que no es raíz de papelera
  Dado un fichero que fue a la papelera con su carpeta
  Cuando se restaura ese fichero
  Entonces responde 409 not_a_trash_root

Escenario: permiso denegado
  Dado un Token de "lucia" con ScopeActions ["read", "write"]
  Cuando envía "Fotos" a la papelera
  Entonces responde 403 node_action_denied y se audita storage.access.denied

Escenario: Nodo raíz
  Dado el Nodo raíz del Espacio
  Cuando se llama a DELETE /api/nodes/{id}
  Entonces responde 409 root_node_immutable
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: subárbol, conflictos, permisos y auditoría |
| Integración | Papelera con PostgreSQL: raíces anidadas, restauración y unicidad de nombres |

## Notas de diseño
- `newName` en la restauración: decisión local (storage.md §6.7).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
