---
id: 0143
titulo: Mover Nodos entre Espacios con traspaso de cuota y regla anti-blanqueo (Q38)
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0007, ADR-0021, ADR-0023, ADR-0025]
depende_de: [0053, 0068, 0077, 0101]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q38](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): movimiento atómico de metadatos; `move` en el origen y `write` en el destino, y además `delete` en el origen por la decisión del usuario en [Q87](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-07); cuota del Espacio destino con el tamaño lógico del subárbol; traspaso entre los dos `UsageCounter(Space)` en la misma transacción (la cuota de usuario no cambia); las ACE propias viajan; confirmación si el versionado del destino es más estricto; regla anti-blanqueo de ADR-0023 (regla 4); no se mueven entre Espacios `DeviceRoot` ni Nodos dentro de un `DeviceRoot`. Sustituye a `409 cross_space_move_not_supported`. Respeta el orden global de bloqueos y la reserva de cuota de E4. Ver [storage.md §12.1](../../docs/modules/storage.md#121-mover-nodos-entre-espacios-q38).

## Alcance
- `MoveNode` con destino en otro Espacio: reglas 1–10 de storage.md §12.1, incluidas:
  - Regla 1 con la **decisión del usuario en [Q87](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)** (resuelta, 2026-11-07): `move` **y `delete`** sobre el Nodo y `write` sobre el destino. Sin `delete`, `403 node_action_denied` (o `404 node_not_found` si tampoco hay `read`, regla de 0139) y `storage.access.denied` con la acción `delete`. Dentro de un mismo Espacio no se pide `delete`.
  - Regla 3 de [Q86](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta: confirmada): si la decisión de `move` o la de `delete` en el origen tiene base `AdminAssignment`, el destino tiene que ser del mismo propietario actual; si no, `403 move_requires_superadmin`.
- Flujo de una transacción con el orden global: `LockTreeAsync` de los dos Espacios por `SpaceId`, filas `Space` `FOR SHARE`, subárbol `FOR UPDATE` y destino `FOR SHARE`, cálculo de `S` bajo bloqueo, contadores de los dos Espacios en orden de clave con la admisión de §2.7, `UPDATE` de `Node.SpaceId` del subárbol y reescritura de `NodeClosure`.
- `409 confirmation_required` con `affectedVersions` y `affectedTrashedNodes`; `409 device_root_cross_space_move`, `409 move_too_large` (`CrossSpaceMoveMaxNodes`), `409 purge_in_progress`, `409 space_deleting` y `507 quota_exceeded`.
- `NodeMoved` con `OldSpaceId` y `NewSpaceId`; auditoría `storage.node.moved` (Espacio de origen) y `storage.node.moved_in` (destino), y `storage.superadmin.access` con base `Superadmin`.
- Regla 2 con la **decisión del usuario D4 (2026-11-07)**: tampoco se mueve nada desde otro Espacio hacia dentro de un `DeviceRoot` (`409 device_root_cross_space_move`).
- **Regla 3 repetida bajo el bloqueo** (revisión del PR #12, B4): en el nivel 2 (filas `Space` con `FOR SHARE`, que se serializan con el cambio de propietario) se releen los dos propietarios y se repite la regla 3 con las bases de las decisiones de `move` y `delete`.
- Revalidación del `SpaceId` tras bloquear (storage.md §12.11) en los dos Espacios, con la infraestructura de [0178](0178-revalidar-el-spaceid-tras-bloquear-y-el-bloqueo-de-arbol.md). El requisito de leer el `SpaceId` después de bloquear en el resto de Storage, que antes estaba aquí, pasa a 0178 (revisión del PR #12, B5 y N8).
- **Actualizar los escenarios de E2**: [0041](../02-almacenamiento/0041-modelar-el-dominio-del-arbol-de-espacios-y-nodos.md) (el dominio falla siempre con `cross_space_move_not_supported`) y [0053](../02-almacenamiento/0053-mover-y-renombrar-nodos-de-forma-atomica.md) (el escenario de mover entre Espacios y el de `DeviceRoot` movido a la raíz de otro Espacio) dejan de esperar ese error. Actualiza esos tests en el mismo PR y dilo en la descripción.

## Fuera de alcance
- `NodeAcl.SpaceId` y limpieza de la ACL (0144). Intercalados de concurrencia completos (0173). Pantalla (0155).

## Criterios de aceptación
```gherkin
Escenario: mover una carpeta a otro Espacio
  Dado "lucia", propietaria de "Lucía" (cuota 10 GB, 2 GB usados) y de "Fotos familia" (cuota 5 GB, 1 GB usado), y la carpeta "Lucía/Viajes" con Versiones por 1,5 GB (0,2 GB en la papelera)
  Cuando "lucia" llama a PATCH /api/nodes/{Viajes} con parentId = raíz de "Fotos familia"
  Entonces responde 204, "Viajes" y todo su subárbol están en "Fotos familia", el uso de "Lucía" baja a 0,5 GB, el de "Fotos familia" sube a 2,5 GB, la cuota de usuario de "lucia" no cambia y sus ACEs propias siguen en los mismos Nodos

Escenario: error, no cabe en el destino
  Dado "Fotos familia" con cuota 2 GB, 1 GB usado y 0,2 GB reservados por un backup
  Cuando "lucia" mueve "Viajes" (1,5 GB)
  Entonces responde 507 quota_exceeded con scope space y nada cambia

Escenario: política más estricta en el destino
  Dado "Fotos familia" con el versionado desactivado y "Viajes" con Versiones anteriores
  Cuando "lucia" mueve sin confirm
  Entonces responde 409 confirmation_required con affectedVersions; con confirm: true se mueve

Escenario: error, mover hacia dentro de un DeviceRoot de otro Espacio
  Dado "lucia" con la carpeta "Fotos familia/Álbum" y el DeviceRoot "Móvil de Lucía" en "Lucía"
  Cuando mueve "Álbum" al DeviceRoot o a una carpeta dentro de él
  Entonces responde 409 device_root_cross_space_move y nada cambia

Escenario: permiso denegado, cambio de propietario entre la autorización y el bloqueo
  Dado "marta" (admin) moviendo una carpeta de "Viajes Pablo" a "Pablo" (los dos de "pablo"), con el movimiento pausado tras autorizar
  Cuando el superadmin cambia el propietario de "Pablo" a "marta" y se reanuda el movimiento
  Entonces responde 403 move_requires_superadmin, nada cambia y se audita storage.access.denied

Escenario: error, carpetas de Dispositivo
  Dado el DeviceRoot "Móvil de Lucía" y la carpeta "Lucía/Copias" que lo contiene
  Cuando "lucia" intenta mover a otro Espacio el DeviceRoot, una carpeta de dentro y "Copias"
  Entonces las tres responden 409 device_root_cross_space_move

Escenario: permiso denegado, blanqueo por un admin
  Dado "marta" (admin) con el Espacio "Viajes Pablo" asignado (propietario "pablo") y propietaria de "Marta"
  Cuando "marta" mueve una carpeta de "Viajes Pablo" a "Marta"
  Entonces responde 403 move_requires_superadmin, nada cambia y se audita storage.access.denied

Escenario: un admin reorganiza los Espacios de un mismo propietario
  Dado "marta" con "pablo" asignado, y "pablo" propietario de "Viajes Pablo" y de "Pablo"
  Cuando "marta" mueve una carpeta de "Viajes Pablo" a "Pablo"
  Entonces se mueve y se audita con base admin_assignment

Escenario: permiso denegado sin write en el destino
  Dado "pablo" con move y delete en "Lucía/Viajes" y solo read en "Fotos familia"
  Cuando mueve "Viajes" a "Fotos familia"
  Entonces responde 403 node_action_denied

Escenario: permiso denegado sin delete en el origen
  Dado "pablo" con read, write y move (sin delete) por ACL en "Lucía/Viajes", y propietario de su Espacio "Pablo"
  Cuando mueve "Viajes" a la raíz de "Pablo"
  Entonces responde 403 node_action_denied, nada cambia (ni el subárbol ni los contadores de los dos Espacios) y se audita storage.access.denied con la acción delete

Escenario: sin delete sí se mueve dentro del mismo Espacio
  Dado "pablo" con read, write y move (sin delete) por ACL en "Lucía/Viajes" y write en "Lucía/Archivo"
  Cuando mueve "Viajes" a "Lucía/Archivo"
  Entonces se mueve como en E2: delete solo se exige al mover a otro Espacio

Escenario: sin delete ni read, el origen no se revela
  Dado "pablo" con move sobre "Lucía/Viajes" pero sin read ni delete (ACE con solo move) y write en "Pablo"
  Cuando mueve "Viajes" a "Pablo"
  Entonces responde 404 node_not_found

Escenario: auditoría en los dos Espacios
  Dado un movimiento correcto de "Lucía" a "Fotos familia"
  Cuando se consulta la auditoría
  Entonces hay storage.node.moved con SpaceId de "Lucía" y crossSpace = true, y storage.node.moved_in con SpaceId de "Fotos familia"
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Reglas (tabla: `DeviceRoot` como Nodo, antepasado o descendiente; acciones concedidas en el origen (`move`, `delete`, `read`) × mismo u otro Espacio; base de las decisiones × propietarios de origen y destino; política y `TrashDays` del destino) |
| Integración | Los escenarios con PostgreSQL y la autorización de E3; `NodeClosure` y `SpaceId` del subárbol tras mover (propiedad de 0044: la clausura coincide con la calculada desde `ParentId`); umbrales del 80 % en los dos contadores; `409 move_too_large` con un límite bajo; recálculo de uso sin deriva tras varios movimientos cruzados |

## Notas de diseño
- **Orden**: se implementa **después de [0178](0178-revalidar-el-spaceid-tras-bloquear-y-el-bloqueo-de-arbol.md)** (fase B de `implementacion-local-e5.md`). 0178 se creó en la revisión del PR #12 con el número siguiente libre y no figura en `depende_de` porque las dependencias declaradas solo apuntan a números menores.
- **Cambio de contrato de E2** (auditoría de coherencia, 2026-11-24, I16): `409 cross_space_move_not_supported` desaparece del contrato de `PATCH /api/nodes/{id}` ([storage.md §12.1](../../docs/modules/storage.md#121-mover-nodos-entre-espacios-q38)). Los escenarios de 0041 y 0053 que lo esperan los actualiza este issue; hasta entonces conservan el error de su etapa. El `DeviceRoot` movido a la raíz de otro Espacio pasa a `409 device_root_cross_space_move`.
- La cuota se comprueba también para el superadmin (decisión local, storage.md §12.1).
- Ninguna reserva de backup se mueve: las Ejecuciones escriben bajo `DeviceRoot`, que no cambian de Espacio.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
