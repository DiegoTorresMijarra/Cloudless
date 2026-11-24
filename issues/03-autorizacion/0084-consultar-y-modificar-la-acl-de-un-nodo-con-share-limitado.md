---
id: 0084
titulo: Consultar y modificar la ACL de un Nodo con share limitado
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0009, ADR-0023]
depende_de: [0052, 0077, 0083]
estado: pendiente
---

## Contexto
`share` es la acción que gestiona la ACL de un Nodo (glosario). Decisiones del usuario: compartir es explícito (un Espacio nace sin ACEs); `share` limitado: **nadie** concede más permisos de los que tiene en ese Nodo **ni modifica ACEs que le afecten a sí mismo**; plantillas Lector, Editor y Gestor en la PWA. Ver [authorization.md §7.1, §7.2 y §10.1](../../docs/modules/authorization.md#71-conceder-o-modificar-una-ace-setace). La concurrencia optimista (`ETag`/`If-Match`), la doble lectura de ancestros antes del commit y las carreras con el borrado de grupos van en 0097.

## Alcance
- Casos de uso `GetNodeAcl`, `SetAce`, `RemoveAce` y `ListAclTemplates`.
- Endpoints: `GET /api/acl/templates`, `GET /api/nodes/{id}/acl`, `PUT /api/nodes/{id}/acl/entries/{principalType}/{principalId}` y `DELETE /api/nodes/{id}/acl/entries/{principalType}/{principalId}`. Las respuestas llevan `version`. Política `InteractiveSession` (`403 interactive_session_required`).
- Permisos: `share` o `admin` para leer la ACL; `share` para cambiarla (`403 node_action_denied`). El permiso se comprueba **antes** de informar de `409 node_in_trash` o `409 space_deleting`.
- **`share` limitado, sin excepciones** (§7.1, paso 3): `Allow ∪ Deny` de la ACE nueva y de la que sustituye o borra ⊆ permisos efectivos del actor (`403 share_exceeds_own_permissions` con las acciones que sobran). Para propietario, superadmin y admin asignado se cumple siempre porque tienen todas las acciones.
- **`ace_affects_self` para todos** (también superadmin, admin asignado y propietario): principal = el propio actor, o un grupo del que es miembro → `403 ace_affects_self`. Única excepción, decisión del usuario en [Q60](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta; ADR-0023): el propietario del Espacio puede poner o quitar ACEs de grupos de los que es miembro en su propio Espacio.
- Validaciones: `400 invalid_action`, `400 invalid_principal_type`, `400 empty_ace`, `400 conflicting_flags`, `404 node_not_found`, `404 principal_not_found`, `404 ace_not_found`, `409 principal_not_active`, `409 node_in_trash`, `409 space_deleting`, `409 acl_too_large`.
- Transacción SERIALIZABLE con el bloqueo de `NodeAcl` y la segunda comprobación de pertenencia, asignación y ACEs de ancestros dentro de la transacción (§7.1, paso 4).
- Auditoría `authorization.ace.set` y `authorization.ace.removed` (antes y después), `authorization.access.denied` y, si el actor es el superadmin en un Espacio ajeno (`AuditAsSuperadmin`), `authorization.superadmin.access`; evento `AceChanged`; `Clear()` de la caché por petición.
- La lista `inherited` de `GET /api/nodes/{id}/acl` aplica las reglas de visibilidad de §7.7 (sin nombre ni id de ancestros que el actor no puede leer).

## Fuera de alcance
- `ETag`/`If-Match`, doble lectura antes del commit, orden de bloqueo con grupos y versión tras borrar un grupo (0097). Marca «sin herencia» (0085). Explicación de permisos (0086). Diálogo de compartir en la PWA (E5). Tool MCP `set_acl` (E8, con aprobación humana).

## Criterios de aceptación
```gherkin
Escenario: la propietaria comparte con un grupo
  Dado "lucia" propietaria del Espacio "Lucía" y "pablo" miembro de "Familia"
  Cuando "lucia" llama a PUT /api/nodes/{fotos}/acl/entries/group/{familia} con allow read e history
  Entonces responde 201 con la nueva version, se audita authorization.ace.set y "pablo" obtiene 200 en GET /api/nodes/{id} sobre "Fotos/2026"

Escenario: la propietaria comparte con un grupo del que es miembro (Q60)
  Dado "lucia" propietaria del Espacio "Lucía" y miembro de "Familia"
  Cuando llama a PUT /api/nodes/{fotos}/acl/entries/group/{familia} con allow read
  Entonces responde 201

Escenario: nadie concede más de lo que tiene
  Dado "pablo" con una ACE en "Fotos" de Allow = read y share puesta por "lucia"
  Cuando concede a "ana" allow read y write en "Fotos"
  Entonces responde 403 share_exceeds_own_permissions indicando write, se audita authorization.access.denied y la ACL no cambia

Escenario: nadie toca ACEs que le afectan, tampoco los privilegiados
  Dado "marta" admin asignada al Espacio "Lucía", el superadmin y "pablo" con share en "Fotos" por la ACE de "Familia"
  Cuando "marta" se pone una ACE de Gestor en "Fotos", el superadmin se pone una ACE en "Fotos" y "pablo" modifica la ACE de "Familia"
  Entonces las tres responden 403 ace_affects_self y no se crea ninguna ACE

Escenario: permiso denegado sin share, antes de revelar el estado
  Dado "pablo" con Allow = read en "Fotos" y la carpeta "Viejo" en la papelera
  Cuando llama a PUT /api/nodes/{fotos}/acl/entries/user/{ana} o a PUT /api/nodes/{viejo}/acl/entries/user/{ana}
  Entonces ambas responden 403 node_action_denied

Escenario: Token o cliente no interactivo
  Dado un Token vigente de "lucia"
  Cuando llama a PUT /api/nodes/{fotos}/acl/entries/group/{familia}
  Entonces responde 403 interactive_session_required

Escenario: ACE no válida, principal inactivo o Nodo en la papelera
  Dado "lucia" con share en "Fotos" y en "Viejo"
  Cuando envía allow y deny con read en ambos, una ACE para un usuario Deactivated, o una ACE sobre "Viejo" en la papelera
  Entonces responde 400 conflicting_flags, 409 principal_not_active o 409 node_in_trash

Escenario: revocar una ACE
  Dado la ACE de "Familia" en "Fotos"
  Cuando "lucia" llama a DELETE /api/nodes/{fotos}/acl/entries/group/{familia}
  Entonces responde 200, se audita authorization.ace.removed y "pablo" recibe 403 node_action_denied en la siguiente petición sobre "Fotos"
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: cada error, `share` limitado (tabla actor × base × acciones pedidas), `ace_affects_self` para cada tipo de actor y la excepción de Q60, orden permiso → estado, auditoría con antes y después |
| Integración | Endpoints con PostgreSQL; efecto inmediato en la autorización; visibilidad de `inherited` |

## Notas de diseño
- Exigir que también `Deny` y la ACE anterior estén dentro de los permisos del actor es una decisión local (authorization.md §7.1).
- Con `ace_affects_self` para todos nadie se pone una ACE **a sí mismo**, así que `UnassignFromAdmin` y `UserRoleChanged` no tienen ACEs propias del admin que borrar (authorization.md §7.1). No impide la vía del «usuario títere» (un admin da ACEs a un usuario que él controla): riesgo aceptado en [Q62](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta), auditado y filtrable en la consulta de auditoría (0090, `targetCreatedBy`).
- `GET /api/acl/templates` devuelve los nombres `reader`, `editor` y `manager`; la PWA (E5) los traduce.
- **Nota de cambio (E5, [Q90](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-07; propagada en la auditoría de coherencia del 2026-11-24)**: en «revocar una ACE», tras quitar la ACE de «Familia» «pablo» ya no tiene `read` y recibe `404 node_not_found`, no `403`. «Permiso denegado sin share» no cambia (tiene `read`); un actor sin `read` en el Nodo recibe `404 node_not_found` en `GET` y en las mutaciones de `/acl` ([authorization.md §14.2 bis](../../docs/modules/authorization.md#142-bis-regla-del-404-en-las-rutas-de-authorization-revisión-del-pr-12-n4)). Lo actualiza el issue [0139](../05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md) en el mismo PR de E5; hasta entonces este issue conserva el `403` de su etapa. Con `read`, el `403` no cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
