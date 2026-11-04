---
id: 0091
titulo: Limpiar la ACL y las asignaciones de Nodos, Espacios y roles que desaparecen
epica: E3 Autorización
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0002]
depende_de: [0062, 0068, 0079, 0085]
estado: pendiente
---

## Contexto
Authorization guarda ACEs, marcas y asignaciones que apuntan a Nodos, Espacios y usuarios de otros módulos, sin FK entre esquemas. Con el mecanismo de eventos de Q36 (tras el commit, manejadores idempotentes y reconciliación), este issue las mantiene limpias. Ver [authorization.md §7.9](../../docs/modules/authorization.md#79-limpieza-y-reconciliación).

## Alcance
- Manejadores en Authorization:
  - `NodePurged` (Storage): `DeleteByNodesAsync` de esos Nodos.
  - `SpaceDeleted` (Storage): `DeleteBySpaceAsync` y borrado de las asignaciones del Espacio, con `authorization.admin_assignment.removed` (`Details.origin = space_deleted`).
  - `UserRoleChanged` (Identity): si deja de ser `admin`, borra sus asignaciones; si deja de ser `user`, las que lo tienen como objetivo; `authorization.admin_assignment.removed` con `Details.origin = role_changed`.
- `ReconcileAcl` en `DeviceCloud.Jobs` (cada `Authorization:Maintenance:ReconcileInterval`): (1) recorre `NodeAcl` por lotes y borra las de Nodos que ya no existen; `authorization.acl.reconciled` con el recuento si borra algo; (2) recorre `AdminAssignment` y borra las inertes (admin sin rol `admin`, usuario objetivo sin rol `user` o inexistente, Espacio inexistente o en `Deleting`) con `authorization.admin_assignment.removed` y `Details.origin = reconciled`. Repara eventos perdidos y carreras con `AssignToAdmin` (Q36), para que una asignación inerte no reviva si el usuario vuelve a ser admin.
- Todos idempotentes.

## Fuera de alcance
- Crear asignaciones automáticas perdidas (no se reparan, authorization.md §7.5). Borrar ACEs de un admin degradado o desasignado: con `ace_affects_self` para todos (0084) no hay ACEs autoconcedidas, y las concedidas por terceros son legítimas. `UserDeactivated` no cambia nada.

## Criterios de aceptación
```gherkin
Escenario: purgar un Nodo borra su ACL
  Dado la carpeta "Viejo" con una ACE y la marca «sin herencia», enviada a la papelera
  Cuando se vacía la papelera con POST /api/spaces/{id}/trash/empty
  Entonces no queda fila NodeAcl ni Ace de "Viejo" ni de sus descendientes

Escenario: eliminar un Espacio borra su ACL y sus asignaciones
  Dado el Espacio "Viajes" con ACEs y asignado a "marta"
  Cuando termina su eliminación tras DELETE /api/spaces/{id}
  Entonces no quedan ACEs del Espacio ni la asignación, y se audita authorization.admin_assignment.removed con origin space_deleted

Escenario: un admin degradado pierde sus asignaciones
  Dado "marta" con rol admin y dos asignaciones
  Cuando el superadmin la cambia a user con PUT /api/admin/users/{id}/role
  Entonces sus asignaciones desaparecen y se audita authorization.admin_assignment.removed con origin role_changed

Escenario: reconciliación de una asignación inerte
  Dado "marta" degradada a user con el evento UserRoleChanged perdido y su asignación al Espacio "Lucía" todavía en BD
  Cuando corre ReconcileAcl y después el superadmin vuelve a promover a "marta" a admin
  Entonces la asignación se borra con authorization.admin_assignment.removed y origin reconciled, y "marta" recibe 403 node_action_denied en GET /api/nodes/{id} sobre "Fotos"

Escenario: reconciliación de ACEs huérfanas
  Dado una fila NodeAcl de un Nodo que ya no existe (evento perdido)
  Cuando corre ReconcileAcl
  Entonces la fila desaparece y se audita authorization.acl.reconciled

Escenario: manejador repetido
  Dado un NodePurged ya procesado
  Cuando se entrega otra vez
  Entonces no falla ni cambia nada
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Manejadores con fakes; idempotencia |
| Integración | Flujos completos con Storage e Identity reales y PostgreSQL; reconciliación por lotes |

## Notas de diseño
- Una ACE huérfana es inofensiva (los `NodeId` no se reutilizan): la reconciliación es higiene, no seguridad.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
