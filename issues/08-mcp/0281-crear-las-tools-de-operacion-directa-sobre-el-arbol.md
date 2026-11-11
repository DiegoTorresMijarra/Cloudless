---
id: 0281
titulo: Crear las tools de operación directa sobre el árbol (create_folder, restore_from_trash)
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0009, ADR-0007, ADR-0023]
depende_de: [0052, 0061, 0275]
estado: pendiente
---

## Contexto
Las operaciones reversibles que no amplían quién ve el contenido se ejecutan sin confirmación, dentro de los permisos efectivos de la IA (ADR-0024: el resto del catálogo no cambia). Tras la revisión del PR #18, `restore_version` pasa a 0285 (puede expulsar Versiones, U2) y `move_node` a 0302 (puede llevar contenido a un destino más compartido, U5); los dos pueden pedir confirmación en dos capas. Ver [mcp.md §4.2](../../docs/modules/mcp.md#42-operación-directa).

## Alcance
- Tools `create_folder(parentId, name)` y `restore_from_trash(nodeId, newName?)` sobre `CreateFolder` y `RestoreFromTrash`.

## Fuera de alcance
- Destructivas (0284), escritura de contenido y `restore_version` (0285), `move_node` (0302).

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
  Dado un Token con [read, write] sobre "Casa/Docs" y la carpeta "Casa/Docs/2026" ya creada
  Cuando crea "2026" otra vez
  Entonces devuelve name_conflict

Escenario: padre fuera del alcance
  Dado un Token con [read, write] sobre "Casa/Docs"
  Cuando llama a create_folder bajo "Casa/Fotos"
  Entonces devuelve node_not_found

Escenario: restaurar desde la papelera
  Dado un Token con [read, write, restore] sobre "Casa" y "Casa/Docs/viejo.txt" en la papelera
  Cuando llama a restore_from_trash
  Entonces el fichero vuelve a "Casa/Docs" y se audita storage.node.restored

Escenario: restaurar desde la papelera sin write en el padre
  Dado un Token con [restore] pero sin write sobre el padre original
  Cuando llama a restore_from_trash
  Entonces devuelve node_action_denied

Escenario: Espacio que se está eliminando
  Dado un Token con [read, write] sobre el Espacio "Viejo", que está en estado Deleting
  Cuando llama a create_folder en su raíz
  Entonces devuelve space_deleting
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Cada tool con el cliente del SDK: camino feliz, sin permiso, fuera del alcance, errores del caso de uso |

## Notas de diseño
- Sin cambios en Storage: las tools usan los casos de uso de E2 y E5 tal cual.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
