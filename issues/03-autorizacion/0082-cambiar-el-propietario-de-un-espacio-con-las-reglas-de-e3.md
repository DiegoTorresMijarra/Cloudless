---
id: 0082
titulo: Cambiar el propietario de un Espacio con las reglas de E3
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0023]
depende_de: [0077, 0081]
estado: pendiente
---

## Contexto
Decisión del usuario: el propietario del Espacio lo puede cambiar el `superadmin` o el admin asignado, con auditoría, salvo que el nuevo propietario sea el propio admin (Q58) o un usuario que él tiene asignado (revisión del PR #8): en la práctica, solo el superadmin; el nuevo propietario pasa a ser inmune a `deny`. El caso de uso `ChangeSpaceOwner` es de Storage (0050); E3 cambia quién puede hacerlo y garantiza su efecto inmediato en la autorización. Coordinado con la reasignación (0069) y la eliminación (0068) de E2. Ver [authorization.md §7.6](../../docs/modules/authorization.md#76-cambio-de-propietario-del-espacio).

## Alcance
- `ChangeSpaceOwner` (`PUT /api/spaces/{id}/owner`): `IAdministrationScope.CanAdministerSpaceAsync` (`403 space_not_manageable`); para un admin, en este orden y antes que `owner_not_found` y `owner_not_active` (para que no pueda enumerar usuarios): nombrarse a sí mismo → `403 cannot_take_ownership` ([Q58](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta); nombrar a un usuario que tiene asignado → `403 owner_change_requires_superadmin` (decisión del usuario en la revisión del PR #8: evita «blanquear» un Espacio asignado convirtiéndolo en uno alcanzable por su propietario, [ADR-0023](../../docs/adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md) regla 4); nombrar a otro usuario → `403 user_not_manageable`. Los tres códigos son nuevos en esa ruta. El superadmin sí puede nombrarse propietario, con auditoría.
- **Escritura condicional**: la actualización usa `WHERE OwnerUserId = @propietarioLeído` (o la versión del Espacio); si el propietario cambió entre la autorización y la transacción, `409 space_owner_changed` y no cambia nada (código: decisión local).
- Se conservan las reglas de E2: `owner_not_found`, `owner_not_active`, `personal_space_owner_fixed`; auditoría `storage.space.owner_changed` y evento `SpaceOwnerChanged`.
- Sin ACE automática para el propietario anterior ([Q58](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; [ADR-0023](../../docs/adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)).
- Con [Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta), `CanAdministerSpaceAsync` también es cierto para los Espacios cuyo propietario actual es un usuario asignado al admin; al cambiar el propietario, los admins del anterior pierden ese acceso y los del nuevo lo ganan (salvo asignación explícita del Espacio).

## Fuera de alcance
- Reasignación de los Espacios de un usuario desactivado (0069, con las reglas de 0081).

## Criterios de aceptación
```gherkin
Escenario: el nuevo propietario es inmune a deny desde la siguiente petición
  Dado el Espacio "Viajes" de "pablo" y una ACE de "ana" en su raíz con Deny = read (fixture en BD)
  Cuando el superadmin cambia el propietario a "ana" con PUT /api/spaces/{viajes}/owner y "ana" llama a GET /api/nodes/{id} sobre la raíz
  Entonces la primera responde 204, la segunda 200 y se audita storage.space.owner_changed

Escenario: el propietario anterior pierde el acceso
  Dado el cambio anterior y ninguna ACE de "pablo" en "Viajes"
  Cuando "pablo" llama a GET /api/nodes/{id} sobre la raíz de "Viajes"
  Entonces responde 403 node_action_denied

Escenario: un admin no cambia el propietario a un usuario que tiene asignado (blanqueo)
  Dado "marta" con el Espacio "Viajes" y el usuario "pablo" asignados
  Cuando "marta" cambia el propietario de "Viajes" a "pablo"
  Entonces responde 403 owner_change_requires_superadmin, se audita storage.access.denied y el propietario no cambia; la misma llamada del superadmin responde 204

Escenario: dos cambios de propietario a la vez
  Dado dos peticiones del superadmin que leen el mismo propietario de "Viajes"
  Cuando ambas intentan cambiarlo (barrera en el test)
  Entonces una responde 204 y la otra 409 space_owner_changed

Escenario: el admin del propietario anterior pierde el acceso (Q53)
  Dado "jorge" con rol admin, con "pablo" asignado y sin asignación al Espacio "Viajes" de "pablo"
  Cuando el superadmin cambia el propietario de "Viajes" a "ana" (no asignada a "jorge") y "jorge" llama a GET /api/nodes/{id} sobre la raíz de "Viajes"
  Entonces la segunda responde 403 node_action_denied

Escenario: permiso denegado a un admin sin asignación
  Dado "marta" sin asignación al Espacio "Lucía" ni a su propietaria
  Cuando llama a PUT /api/spaces/{lucía}/owner
  Entonces responde 403 space_not_manageable y se audita storage.access.denied

Escenario: un admin no se nombra propietario
  Dado "marta" con el Espacio "Viajes" asignado
  Cuando cambia el propietario a "marta"
  Entonces responde 403 cannot_take_ownership, se audita storage.access.denied y el propietario no cambia

Escenario: el superadmin se nombra propietario
  Dado el superadmin y el Espacio "Viajes" de "pablo"
  Cuando cambia el propietario a sí mismo
  Entonces responde 204 y se audita storage.space.owner_changed

Escenario: el admin elige un propietario fuera de su alcance
  Dado "marta" con el Espacio "Viajes" asignado y "ana" sin asignar
  Cuando cambia el propietario a "ana"
  Entonces responde 403 user_not_manageable y el propietario no cambia

Escenario: un admin no puede enumerar usuarios con el cambio de propietario
  Dado "marta" con el Espacio "Viajes" asignado
  Cuando cambia el propietario a un userId que no existe, o a un usuario desactivado no asignado
  Entonces ambas responden 403 user_not_manageable (no 404 owner_not_found ni 409 owner_not_active) y el propietario no cambia

Escenario: Espacio personal
  Dado el Espacio personal de "pablo", activo
  Cuando el superadmin intenta cambiar su propietario
  Entonces responde 409 personal_space_owner_fixed
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Reglas de quién puede y a quién, con fakes |
| Integración | Efecto inmediato del cambio en `IAuthorizationService` (sin caché global) con PostgreSQL |

## Notas de diseño
- Restringir el nuevo propietario al alcance del admin es una decisión local; prohibir que se nombre a sí mismo lo decidió el usuario en Q58 y exigir al superadmin cuando el nuevo propietario es un usuario asignado, en la revisión del PR #8 (authorization.md §7.6). Juntas, estas reglas dejan el cambio de propietario solo al superadmin.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
