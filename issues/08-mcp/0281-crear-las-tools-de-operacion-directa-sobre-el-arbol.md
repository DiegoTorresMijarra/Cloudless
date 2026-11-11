---
id: 0281
titulo: Crear las tools de operación directa sobre el árbol (create_folder, move_node, restore_version, restore_from_trash)
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0007, ADR-0023]
depende_de: [0053, 0058, 0061, 0275]
estado: pendiente
---

## Contexto
Las operaciones reversibles se ejecutan sin confirmación, dentro de los permisos efectivos de la IA (ADR-0024: el resto del catálogo no cambia). `move_node` solo dentro del mismo Espacio: mover entre Espacios cambia cuota, política y acceso ([Q110](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), propuesta aplicada). Ver [mcp.md §4.2](../../docs/modules/mcp.md#42-operación-directa).

## Alcance
- Tools `create_folder(parentId, name)`, `move_node(nodeId, newParentId?, newName?)`, `restore_version(nodeId, versionId)` y `restore_from_trash(nodeId, newName?)` sobre `CreateFolder`, `MoveNode`/`RenameNode`, `RestoreVersion` y `RestoreFromTrash`.
- `move_node` con destino en otro Espacio → `cross_space_move_not_allowed` antes de llamar al caso de uso (con la regla del `404` sobre `newParentId`).
- `confirmation_required` de `MoveNode` (política más estricta en el destino) → la tool lo devuelve como error con `affectedVersions`; sin MRTR en E8 **(decisión local: es una confirmación de política, no una acción destructiva)**.

## Fuera de alcance
- Destructivas (0284), escritura de contenido (0285).

## Criterios de aceptación
```gherkin
Escenario: crear carpeta
  Dado un Token con [read, write] sobre "Casa/Docs"
  Cuando llama a create_folder con parentId "Docs" y name "2026"
  Entonces se crea la carpeta, la respuesta trae su id y se audita storage.node.created con Details.mcpCallId

Escenario: crear sin write
  Dado un Token con [read]
  Cuando llama a create_folder
  Entonces devuelve node_action_denied y se audita storage.access.denied

Escenario: nombre en conflicto
  Cuando crea "2026" otra vez
  Entonces devuelve name_conflict

Escenario: mover dentro del Espacio
  Dado un Token con [read, write, move] sobre "Casa"
  Cuando mueve "Casa/Docs/a.txt" a "Casa/Archivo"
  Entonces el fichero queda en "Casa/Archivo"

Escenario: mover a otro Espacio
  Dado el mismo Token con alcance también sobre el Espacio "Trabajo"
  Cuando mueve "Casa/Docs/a.txt" a "Trabajo/Docs"
  Entonces devuelve cross_space_move_not_allowed y no se mueve nada

Escenario: destino fuera del alcance
  Cuando mueve a una carpeta fuera de su alcance
  Entonces devuelve node_not_found

Escenario: restaurar una Versión
  Dado un Token con [read, history, restore] y "notas.txt" con dos Versiones
  Cuando llama a restore_version con la anterior
  Entonces se crea una Versión actual nueva con ese contenido

Escenario: restaurar desde la papelera sin write en el padre
  Dado un Token con [restore] pero sin write sobre el padre original
  Cuando llama a restore_from_trash
  Entonces devuelve node_action_denied

Escenario: Espacio que se está eliminando
  Cuando opera sobre un Nodo de un Espacio en estado Deleting
  Entonces devuelve space_deleting
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Cada tool con el cliente del SDK: camino feliz, sin permiso, fuera del alcance, errores del caso de uso, entre Espacios |

## Notas de diseño
- Sin cambios en Storage: las tools usan los casos de uso de E2 y E5 tal cual.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
