---
id: 0084
titulo: Consultar y modificar la ACL de un Nodo con share limitado
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0009]
depende_de: [0052, 0077, 0083]
estado: pendiente
---

## Contexto
`share` es la acción que gestiona la ACL de un Nodo (glosario). Decisiones del usuario: compartir es explícito (un Espacio nace sin ACEs); `share` limitado: nadie concede más permisos de los que tiene en ese Nodo ni modifica ACEs que le afecten a sí mismo; plantillas Lector, Editor y Gestor en la PWA. Ver [authorization.md §7.1, §7.2 y §10.1](../../docs/modules/authorization.md#71-conceder-o-modificar-una-ace-setace).

## Alcance
- Casos de uso `GetNodeAcl`, `SetAce`, `RemoveAce` y `ListAclTemplates`.
- Endpoints: `GET /api/acl/templates`, `GET /api/nodes/{id}/acl` (con `ETag`), `PUT /api/nodes/{id}/acl/entries/{principalType}/{principalId}` y `DELETE /api/nodes/{id}/acl/entries/{principalType}/{principalId}` (con `If-Match` opcional). Política `InteractiveSession` (`403 interactive_session_required`).
- Permisos: `share` o `admin` para leer la ACL; `share` para cambiarla (`403 node_action_denied`).
- **`share` limitado** (§7.1, paso 3): `Allow ∪ Deny` de la ACE nueva y de la que sustituye o borra ⊆ permisos efectivos del actor (`403 share_exceeds_own_permissions` con las acciones que sobran); principal = el actor o un grupo suyo → `403 ace_affects_self`. Ambas solo cuando la base del actor es `Acl`.
- Validaciones: `400 invalid_action`, `400 invalid_principal_type`, `400 empty_ace`, `400 conflicting_flags`, `404 node_not_found`, `404 principal_not_found`, `404 ace_not_found`, `409 principal_not_active`, `409 node_in_trash`, `409 space_deleting`, `409 acl_too_large`, `412 acl_version_mismatch`.
- Transacción SERIALIZABLE con el bloqueo de `NodeAcl` y la segunda comprobación dentro de la transacción (§7.1, paso 4); FK de grupo borrado → `404 principal_not_found`.
- Auditoría `authorization.ace.set` y `authorization.ace.removed` (antes y después) y `authorization.access.denied`; evento `AceChanged`; `Clear()` de la caché por petición.

## Fuera de alcance
- Marca «sin herencia» (0085). Explicación de permisos (0086). Diálogo de compartir en la PWA (E5). Tool MCP `set_acl` (E8, con aprobación humana).

## Criterios de aceptación
```gherkin
Escenario: la propietaria comparte con un grupo
  Dado "lucia" propietaria del Espacio "Lucía" y "pablo" miembro de "Familia"
  Cuando "lucia" llama a PUT /api/nodes/{fotos}/acl/entries/group/{familia} con allow read e history
  Entonces responde 201 con la nueva version, se audita authorization.ace.set y "pablo" obtiene 200 en GET /api/nodes/{id} sobre "Fotos/2026"

Escenario: nadie concede más de lo que tiene
  Dado "pablo" con una ACE propia en "Fotos" de Allow = read y share
  Cuando concede a "ana" allow read y write en "Fotos"
  Entonces responde 403 share_exceeds_own_permissions indicando write, se audita authorization.access.denied y la ACL no cambia

Escenario: no puede tocar ACEs que le afectan
  Dado "pablo" con share en "Fotos" por la ACE de "Familia", de la que es miembro
  Cuando modifica la ACE de "Familia" o la suya propia en "Fotos"
  Entonces ambas responden 403 ace_affects_self

Escenario: permiso denegado sin share
  Dado "pablo" con Allow = read en "Fotos"
  Cuando llama a GET /api/nodes/{fotos}/acl o a PUT /api/nodes/{fotos}/acl/entries/user/{ana}
  Entonces ambas responden 403 node_action_denied

Escenario: Token o cliente no interactivo
  Dado un Token vigente de "lucia"
  Cuando llama a PUT /api/nodes/{fotos}/acl/entries/group/{familia}
  Entonces responde 403 interactive_session_required

Escenario: edición concurrente
  Dado dos pestañas de "lucia" que leyeron GET /api/nodes/{fotos}/acl con la misma version
  Cuando ambas envían PUT con If-Match de esa version
  Entonces la primera responde 200 o 201 y la segunda 412 acl_version_mismatch

Escenario: ACE no válida, principal inactivo o Nodo en la papelera
  Dado "lucia" con share en "Fotos"
  Cuando envía allow y deny con read en ambos, una ACE para un usuario Deactivated, o una ACE sobre un Nodo en la papelera
  Entonces responde 400 conflicting_flags, 409 principal_not_active o 409 node_in_trash

Escenario: revocar una ACE
  Dado la ACE de "Familia" en "Fotos"
  Cuando "lucia" llama a DELETE /api/nodes/{fotos}/acl/entries/group/{familia}
  Entonces responde 200, se audita authorization.ace.removed y "pablo" recibe 403 node_action_denied en la siguiente petición sobre "Fotos"
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: cada error, `share` limitado (tabla actor × base × acciones pedidas), `ace_affects_self`, exención de propietario, superadmin y admin asignado, auditoría con antes y después |
| Integración | Endpoints con PostgreSQL; `ETag`/`If-Match`; grupo borrado en paralelo → `404 principal_not_found`; efecto inmediato en la autorización |

## Notas de diseño
- Exigir que también `Deny` y la ACE anterior estén dentro de los permisos del actor es una decisión local (authorization.md §7.1).
- `GET /api/acl/templates` devuelve los nombres `reader`, `editor` y `manager`; la PWA (E5) los traduce.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
