---
id: 0069
titulo: Reasignar la propiedad de los Espacios de un usuario desactivado
epica: E2 Almacenamiento
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0008]
depende_de: [0051, 0056, 0057, 0067]
estado: pendiente
---

## Contexto
E1 deja a E2 la reasignación de la propiedad de los Espacios y Versiones de los usuarios desactivados. Ver [storage.md §6.11](../../docs/modules/storage.md#611-usuarios-desactivados-reacción-y-reasignación).

## Alcance
- `ReassignUserSpaces` (`POST /api/admin/users/{id}/spaces/reassign` con `toUserId`): usuario origen `Deactivated` (`409 user_not_deactivated`), destino `Active` (`409 target_not_active`) y distinto (`409 same_user`); reglas de `StorageAdministrationPolicy` sobre ambos.
- En una transacción: todos los Espacios del origen pasan al destino; el personal pasa a `Kind = Shared` (conserva nombre y contenido); se limpia `OwnerInactiveSince`.
- Las Versiones conservan su autor; los contadores de usuario no cambian.
- Eventos `SpaceOwnerChanged`; auditoría `storage.user.spaces_reassigned` con la lista de Espacios.

## Fuera de alcance
- Borrado definitivo del usuario: fuera del MVP ([Q42](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); el usuario sigue `Deactivated` tras la reasignación.

## Criterios de aceptación
```gherkin
Escenario: reasignar
  Dado "lucia" desactivada con su Espacio personal y "Viajes"
  Cuando el superadmin los reasigna a "pablo"
  Entonces responde 200 con ambos ids, "pablo" es propietario de los dos, el personal de "lucia" pasa a Shared y se audita storage.user.spaces_reassigned

Escenario: la autoría se conserva
  Dado una Versión subida por "lucia" en "Viajes"
  Cuando se reasigna "Viajes" a "pablo"
  Entonces GET /api/nodes/{id}/versions sigue mostrando a "lucia" como autora y el uso de "pablo" no cambia

Escenario: usuario no desactivado
  Dado "lucia" activa
  Cuando se intenta reasignar sus Espacios
  Entonces responde 409 user_not_deactivated

Escenario: destino no activo o igual al origen
  Dado "lucia" desactivada
  Cuando el destino es otro desactivado o la propia "lucia"
  Entonces responde 409 target_not_active o 409 same_user

Escenario: permiso denegado
  Dado un admin y un origen con rol admin
  Cuando intenta reasignar sus Espacios
  Entonces responde 403 user_not_manageable y se audita storage.access.denied

Escenario: la reconciliación no deshace la reasignación
  Dado "lucia" desactivada cuyos Espacios se han reasignado a "pablo"
  Cuando se ejecuta la reconciliación
  Entonces "lucia" sigue sin Espacios propios
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Reglas, permisos, eventos y auditoría con fakes |
| Integración | Reasignación con PostgreSQL y usuarios reales desactivados (0033) |

## Notas de diseño
- El Espacio personal reasignado pasa a compartido (decisión local). Mientras el usuario siga `Deactivated`, la reconciliación **no** le crea otro (0051); si se reactiva, vuelve a ser `Active` y la reconciliación le crea uno nuevo.
- Reglas de E3 (0081, decisión del usuario en [Q58](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta): un `admin` nunca es el destino de la reasignación (`403 cannot_take_ownership`) y, si el destino es un usuario que él tiene asignado, la reasignación la hace el superadmin (`403 owner_change_requires_superadmin`, revisión del PR #8); el `superadmin` sí puede ser destino, con auditoría; no se crea ninguna ACE automática para el propietario anterior. El Espacio personal solo lo reasigna el superadmin, aunque el admin acceda a él por [Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) ([Q67](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). La escritura es condicional sobre el propietario leído (`409 space_owner_changed`).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
