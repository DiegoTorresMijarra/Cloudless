---
id: 0302
titulo: Crear la tool move_node con confirmación en dos capas si el destino es más compartido
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0007, ADR-0023, ADR-0036]
depende_de: [0053, 0094, 0284, 0300]
estado: pendiente
---

## Contexto
Decisión del usuario U5 (2026-11-11, revisión del PR #18): si en el destino de `move_node` hay principales con `read` efectivo que no lo tenían sobre el origen, la operación pide **confirmación en dos capas** con quién ganaría acceso. `move_node` sigue limitado al mismo Espacio ([Q110](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), propuesta aplicada y confirmada por el usuario el 2026-11-11). Se movió aquí desde 0281. Para `write_file`, detectar que el contenido viene de una carpeta menos compartida no es fiable en un servidor sin estado: es un **riesgo aceptado** documentado, no se implementa. Ver [mcp.md §5.6](../../docs/modules/mcp.md#56-destino-más-compartido-u5) y [authorization.md §16.5](../../docs/modules/authorization.md#165-lectores-nuevos-de-un-destino-u5).

## Alcance
- `IAuthorizationQueries.GetNewReadersAsync(nodeId, destParentId, maxCandidates)` en Authorization: candidatos de la cadena de herencia del destino con `read` en `allow` (grupos expandidos; sin propietario, admins asignados ni superadmins), decisión exacta por candidato sobre el destino y el origen, acotado a `Mcp:SharingDelta:MaxPrincipals` (200); `Truncated` si hay más.
- Tool `move_node(nodeId, newParentId?, newName?)` sobre `MoveNode`/`RenameNode`: destino en otro Espacio → `cross_space_move_not_allowed`; con lectores nuevos o `Truncated` (o tiempo límite o `AuthorizationBusyException`) → dos capas (MRTR con solo el número de personas; aprobación con la lista saneada de como mucho 20 nombres y «y N más» en la PWA). Un renombrado sin cambio de padre no hace el cálculo.
- Operación aprobable `storage.move_node` (`TwoLayer`); huella: (`NodeId`, `ParentId`, `NormalizedName`, `State`) del Nodo y del destino. El nombre nuevo, si lo da la IA, va en `aiText` (N5).
- `confirmation_required` de `MoveNode` por política más estricta en el destino: se trata con las mismas dos capas, con `affectedVersions`.
- Añade sus casos a la suite de contrato de 0295.

## Fuera de alcance
- Mover entre Espacios (Q110). Detectar en `write_file` el origen del contenido (riesgo aceptado, mcp.md §5.6).

## Criterios de aceptación
```gherkin
Escenario: mover a un destino igual de compartido
  Dado un Token con [read, write, move] sobre "Casa" y RequireOutOfBandApproval false, sin ACEs en "Casa/Docs" ni en "Casa/Archivo"
  Cuando mueve "Casa/Docs/a.txt" a "Casa/Archivo"
  Entonces el fichero queda en "Casa/Archivo" sin pedir confirmación

Escenario: mover a un destino más compartido
  Dado "Casa/Familia" con una ACE del grupo "Familia" (3 miembros) con read, y "Casa/Privado" sin ACEs
  Y un cliente con MRTR y el mismo Token
  Cuando mueve "Casa/Privado/diario.txt" a "Casa/Familia"
  Entonces recibe input_required con «3 personas más podrán ver «diario.txt»», sin nombres, y solo al confirmar se mueve

Escenario: más compartido y sin MRTR
  Dado un cliente sin MRTR
  Cuando hace el mismo movimiento
  Entonces recibe approval_required y el detalle de la PWA lista los 3 miembros saneados

Escenario: demasiados candidatos
  Dado MaxPrincipals 2 y el mismo destino
  Cuando mueve "diario.txt"
  Entonces el cálculo se trunca y se pide confirmación igualmente

Escenario: un deny en el destino
  Dado una ACE del grupo "Familia" con read en "Casa/Familia" y una ACE individual de "pepe" con deny read en esa carpeta
  Cuando se calculan los lectores nuevos
  Entonces "pepe" no aparece

Escenario: mover a otro Espacio
  Dado el mismo Token con alcance también sobre el Espacio "Trabajo"
  Cuando mueve "Casa/Docs/a.txt" a "Trabajo/Docs"
  Entonces devuelve cross_space_move_not_allowed y no se mueve nada

Escenario: destino fuera del alcance
  Dado un Token con [read, write, move] sobre "Casa/Docs"
  Cuando mueve "Casa/Docs/a.txt" a "Casa/Fotos"
  Entonces devuelve node_not_found

Escenario: permiso denegado
  Dado un Token con [read, write] sobre "Casa" (sin move)
  Cuando mueve "Casa/Docs/a.txt" a "Casa/Archivo"
  Entonces devuelve node_action_denied, sin confirmación ni solicitud, y se audita storage.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Lectores nuevos: tabla con ACEs de usuario y de grupo, `deny`, cortes de herencia y ACEs propias del Nodo movido |
| Integración | Tool con el cliente del SDK, con y sin MRTR; tiempo del cálculo con 200 candidatos (objetivo de 0094) |
| Contrato MCP | Casos añadidos a la suite de 0295 |

## Notas de diseño
- El texto MRTR no da nombres porque el cliente (y la IA) también lo leen; la lista con nombres la ve solo el humano en la PWA **(decisión local)**.
- Se creó en la revisión del PR #18 con un número mayor; necesita 0300 (que ya declara) y la fase F.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
