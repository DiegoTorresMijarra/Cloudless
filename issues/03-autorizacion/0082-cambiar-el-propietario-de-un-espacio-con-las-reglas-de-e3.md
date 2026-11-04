---
id: 0082
titulo: Cambiar el propietario de un Espacio con las reglas de E3
epica: E3 Autorización
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0023]
depende_de: [0077, 0081]
estado: pendiente
---

## Contexto
Decisión del usuario: el propietario del Espacio lo puede cambiar el `superadmin` o el admin asignado, con auditoría; el nuevo propietario pasa a ser inmune a `deny`. El caso de uso `ChangeSpaceOwner` es de Storage (0050); E3 cambia quién puede hacerlo y garantiza su efecto inmediato en la autorización. Coordinado con la reasignación (0069) y la eliminación (0068) de E2. Ver [authorization.md §7.6](../../docs/modules/authorization.md#76-cambio-de-propietario-del-espacio).

## Alcance
- `ChangeSpaceOwner` (`PUT /api/spaces/{id}/owner`): `IAdministrationScope.CanAdministerSpaceAsync` (`403 space_not_manageable`); un admin **no puede nombrarse propietario a sí mismo** (`403 cannot_take_ownership`) y solo puede elegir a un usuario asignado (`403 user_not_manageable`); ambos códigos son nuevos en esa ruta. El superadmin sí puede nombrarse propietario, con auditoría. Propuesta por defecto de [Q58](../../docs/research/04-handoff-especificador.md#preguntas-abiertas).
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

Escenario: el admin asignado cambia el propietario a un usuario asignado
  Dado "marta" con el Espacio "Viajes" y el usuario "pablo" asignados
  Cuando cambia el propietario a "pablo"
  Entonces responde 204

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
- Restringir el nuevo propietario al alcance del admin es una decisión local; prohibir que se nombre a sí mismo lo decidió el usuario en Q58 (authorization.md §7.6).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
