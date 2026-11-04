---
id: 0083
titulo: Gestionar grupos de usuarios planos y sus miembros
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0023]
depende_de: [0079]
estado: pendiente
---

## Contexto
ADR-0007 y Q2: grupos de usuarios en el MVP (p. ej. «Familia»), asignables en las ACL; un usuario puede estar en varios. Decisión del usuario: grupos **planos**; los crean y gestionan el `superadmin` y los `admin`, estos últimos sobre sus usuarios asignados. Ver [authorization.md §7.4 y §10.2](../../docs/modules/authorization.md#74-grupos).

## Alcance
- Casos de uso `CreateGroup`, `RenameGroup`, `DeleteGroup`, `ListGroups`, `GetGroup`, `AddGroupMember` y `RemoveGroupMember` con los errores de §6: `400 invalid_group_name`, `404 group_not_found`, `404 user_not_found`, `409 group_name_taken`, `409 not_an_admin`, `409 user_not_active`, `409 confirmation_required`, `403 group_not_manageable`, `403 user_not_manageable`, `403 cannot_add_self` y `403 cannot_remove_self`.
- Endpoints `GET/POST /api/admin/groups`, `GET/PATCH/DELETE /api/admin/groups/{id}`, `PUT/DELETE /api/admin/groups/{id}/members/{userId}` (sesión interactiva; `superadmin` o `admin`).
- Reglas: un grupo creado por un admin lo gestiona él (`ManagedByAdminUserId`); el superadmin puede indicar `managedByAdminUserId` (`409 not_an_admin` si no es admin); un admin solo gestiona sus grupos (`403 group_not_manageable`) y solo añade usuarios asignados (`403 user_not_manageable`); puede quitar a cualquier otro miembro de sus grupos; usuario desactivado → `409 user_not_active`.
- Borrar un grupo con ACEs exige `confirm` (`409 confirmation_required` con `aceCount`); la cascada borra miembros y ACEs.
- Bloqueo de la fila del grupo al añadir miembros y al borrar (authorization.md §7.4); al borrar, 0097 añade el bloqueo y la subida de versión de las ACL afectadas.
- **Nadie se añade a sí mismo a un grupo**, tampoco el `superadmin`: `403 cannot_add_self`, comprobado antes que el resto de reglas de `AddGroupMember` (decisión del usuario en [Q61](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; [ADR-0023](../../docs/adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)). Riesgo aceptado y documentado de gestionar la pertenencia sin `share` limitado (Q61). **Nadie se quita a sí mismo de un grupo**, tampoco el `superadmin`: `403 cannot_remove_self`, comprobado antes que el resto de reglas de `RemoveGroupMember` (decisión del usuario en [Q68](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta): salir de un grupo con `deny` puede concederle acceso. `Clear()` de la caché por petición tras cada cambio.
- Auditoría `authorization.group.created`, `authorization.group.renamed`, `authorization.group.deleted` (con `aceCount`), `authorization.group.member_added`, `authorization.group.member_removed`, y `authorization.access.denied` en los `403`. Eventos `GroupMembershipChanged` y `GroupDeleted`.

## Fuera de alcance
- Grupos anidados (no se admiten). ACEs de grupo (0084). Pantallas (0095).

## Criterios de aceptación
```gherkin
Escenario: el superadmin crea el grupo Familia
  Dado el superadmin
  Cuando llama a POST /api/admin/groups con name "Familia"
  Entonces responde 201 y se audita authorization.group.created

Escenario: nombre repetido
  Dado el grupo "Familia"
  Cuando se crea otro con name "familia"
  Entonces responde 409 group_name_taken

Escenario: el admin crea un grupo y añade a un usuario asignado
  Dado "marta" con rol admin y "pablo" asignado
  Cuando crea el grupo "Primos" y llama a PUT /api/admin/groups/{primos}/members/{pablo}
  Entonces ambas tienen éxito, el grupo queda gestionado por "marta" y se audita authorization.group.member_added

Escenario: el admin añade a un usuario no asignado
  Dado "marta" con el grupo "Primos" y "ana" sin asignar
  Cuando llama a PUT /api/admin/groups/{primos}/members/{ana}
  Entonces responde 403 user_not_manageable y se audita authorization.access.denied

Escenario: el admin toca un grupo que no gestiona
  Dado el grupo "Familia" creado por el superadmin
  Cuando "marta" llama a PATCH /api/admin/groups/{familia}
  Entonces responde 403 group_not_manageable

Escenario: un user no gestiona grupos
  Dado "pablo" con rol user
  Cuando llama a POST /api/admin/groups
  Entonces responde 403

Escenario: borrar un grupo con ACEs exige confirmación
  Dado el grupo "Familia" con ACEs en dos Nodos (fixture en BD)
  Cuando el superadmin llama a DELETE /api/admin/groups/{familia} sin confirm
  Entonces responde 409 confirmation_required con aceCount 2, y con confirm responde 204 y las ACEs desaparecen

Escenario: miembro desactivado
  Dado "pablo" Deactivated
  Cuando el superadmin lo añade a "Familia"
  Entonces responde 409 user_not_active

Escenario: nadie se añade a sí mismo a un grupo (Q61)
  Dado el grupo "Familia" con una ACE de Gestor en el Espacio "Lucía"
  Cuando el superadmin llama a PUT /api/admin/groups/{familia}/members/{su propio id}, o un admin a PUT /api/admin/groups/{su grupo}/members/{su propio id}
  Entonces ambas responden 403 cannot_add_self, se audita authorization.access.denied y no se añade ningún miembro

Escenario: nadie se quita a sí mismo de un grupo (Q68)
  Dado "marta" (admin) miembro del grupo "Familia", que gestiona, y el superadmin miembro del grupo "Viajeros"
  Cuando "marta" llama a DELETE /api/admin/groups/{familia}/members/{marta}, o el superadmin a DELETE /api/admin/groups/{viajeros}/members/{su propio id}
  Entonces ambas responden 403 cannot_remove_self, se audita authorization.access.denied y la pertenencia no cambia; el superadmin sí puede quitar a "marta" de "Familia"
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes; tabla de verdad actor × gestor del grupo × asignación del miembro × operación |
| Integración | Endpoints con PostgreSQL; cascada; idempotencia de añadir y quitar; añadir un miembro y borrar el grupo a la vez no deja miembros huérfanos |

## Notas de diseño
- Quitar a un usuario de un grupo **puede darle acceso** (authorization.md §5.3); lo documenta un test.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
