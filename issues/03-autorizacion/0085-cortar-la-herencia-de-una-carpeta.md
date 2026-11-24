---
id: 0085
titulo: Cortar la herencia de la ACL en una carpeta
epica: E3 Autorización
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0023]
depende_de: [0053, 0084]
estado: pendiente
---

## Contexto
Decisión del usuario: una carpeta puede marcarse «sin herencia»; entonces solo valen sus propias ACEs (y las de su subárbol). La marca exige `share` y se audita. Ver [authorization.md §7.3](../../docs/modules/authorization.md#73-cortar-la-herencia-setinheritance) y la tabla D de §5.2.

## Alcance
- Caso de uso `SetInheritance` y `PUT /api/nodes/{id}/acl/inheritance` con `{inherit}` (idempotente; sesión interactiva).
- Permiso: `share` sobre el Nodo (`403 node_action_denied`), comprobado **antes** de informar de `409 node_in_trash` o `409 space_deleting`. Si el actor es el superadmin en un Espacio ajeno, `authorization.superadmin.access`. Errores `400 not_a_folder`, `400 inheritance_not_applicable`, `404 node_not_found`, `409 node_in_trash`, `409 space_deleting`.
- Transacción con el bloqueo de `NodeAcl`; `Version + 1`; evento `InheritanceChanged`; auditoría `authorization.inheritance.cut` / `authorization.inheritance.restored`; `Clear()` de la caché.
- `GET /api/nodes/{id}/acl` (0084) muestra `inheritanceCut` y deja de listar como heredadas las ACEs por encima de la marca (`inheritanceStopsAt`).
- Mover (`PATCH /api/nodes/{id}`, 0053) no cambia nada en Authorization: la marca va con el Nodo.
- **Restablecer la herencia** (`inherit: true`) reactiva ACEs de ancestros y puede dar a terceros más de lo que tiene el actor. Decisión del usuario en [Q63](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta; ADR-0023), aplicada aquí: se exige el `share` limitado sobre las acciones que se reactivarían (unión de `Allow ∪ Deny` de las ACEs de los ancestros hasta el siguiente corte ⊆ permisos efectivos del actor); si no, `403 share_exceeds_own_permissions`. Cortar no tiene esta restricción (nunca concede).

## Fuera de alcance
- Copiar las ACEs heredadas al cortar (no se hace en el MVP, decisión local). Explicación (0086).

## Criterios de aceptación
```gherkin
Escenario: cortar la herencia deja fuera las ACEs de los ancestros
  Dado una ACE de "Familia" con Allow = read en la raíz del Espacio "Lucía" y "pablo" en "Familia"
  Cuando "lucia" llama a PUT /api/nodes/{privado}/acl/inheritance con inherit false
  Entonces responde 204, se audita authorization.inheritance.cut y "pablo" recibe 403 node_action_denied en GET /api/nodes/{id} sobre "Privado/notas.txt"

Escenario: las ACEs propias de la carpeta marcada siguen valiendo
  Dado "Privado" marcada y una ACE de "pablo" en "Privado" con Allow = read
  Cuando "pablo" llama a GET /api/nodes/{id} sobre "Privado/notas.txt"
  Entonces responde 200

Escenario: la propietaria no se ve afectada
  Dado "Privado" marcada sin ACEs propias
  Cuando "lucia" llama a GET /api/nodes/{id} sobre "Privado"
  Entonces responde 200

Escenario: la marca viaja al mover la carpeta
  Dado "Privado" marcada y la carpeta "Archivo" con una ACE de "Familia" de Allow = read
  Cuando "lucia" mueve "Privado" bajo "Archivo" con PATCH /api/nodes/{id}
  Entonces "pablo" sigue recibiendo 403 node_action_denied sobre "Archivo/Privado/notas.txt"

Escenario: restablecer la herencia
  Dado "Privado" marcada
  Cuando "lucia" envía inherit true
  Entonces responde 204, se audita authorization.inheritance.restored y "pablo" vuelve a obtener 200 sobre "Privado/notas.txt"

Escenario: restablecer la herencia no concede más de lo que tiene el actor (Q63)
  Dado "Privado" marcada, una ACE de "pablo" en "Privado" con Allow = read y share, y una ACE de "Familia" con Allow = write en la raíz del Espacio
  Cuando "pablo" envía inherit true sobre "Privado"
  Entonces responde 403 share_exceeds_own_permissions indicando write y la marca se conserva

Escenario: permiso denegado sin share
  Dado "pablo" con Allow = read y write en "Privado"
  Cuando llama a PUT /api/nodes/{privado}/acl/inheritance
  Entonces responde 403 node_action_denied y se audita authorization.access.denied

Escenario: fichero o raíz
  Dado "lucia"
  Cuando intenta marcar un File o el Nodo raíz del Espacio
  Entonces responde 400 not_a_folder o 400 inheritance_not_applicable
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Caso de uso con fakes: errores, permiso, auditoría, idempotencia, `share` limitado al restablecer |
| Integración | Tabla D de authorization.md §5.2 contra la API con PostgreSQL; mover un Nodo marcado y mover un Nodo dentro de un subárbol marcado |

## Notas de diseño
- Cortar nunca concede acceso por ACL (authorization.md §5.3); por eso no hay restricción de «afecta a sí mismo».
- **Nota de cambio (E5, [Q90](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-07; propagada en la auditoría de coherencia del 2026-11-24)**: en «cortar la herencia deja fuera las ACEs de los ancestros», «la marca viaja al mover la carpeta» y en el `403 node_action_denied` de `GET /api/nodes/{id}` que sufre «pablo» tras cortar, pasa a `404 node_not_found` porque pierde el `read`. Los `403 share_exceeds_own_permissions` y «permiso denegado sin share» (con `read`) no cambian; sin `read`, `PUT …/acl/inheritance` responde `404 node_not_found`. Lo actualiza el issue [0139](../05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md) en el mismo PR de E5; hasta entonces este issue conserva el `403` de su etapa. Con `read`, el `403` no cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
