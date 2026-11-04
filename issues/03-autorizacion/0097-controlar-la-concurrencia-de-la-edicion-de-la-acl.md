---
id: 0097
titulo: Controlar la concurrencia de la edición de la ACL con ETag, doble lectura y orden de bloqueo
epica: E3 Autorización
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0006, ADR-0017]
depende_de: [0053, 0083, 0084]
estado: pendiente
---

## Contexto
Dividido de 0084 para mantenerlo en tamaño M. La edición de la ACL se cruza con otros editores, con movimientos del Nodo (Storage) y con el borrado de grupos. Ver [authorization.md §7.1, paso 4, §7.4 y §7.10](../../docs/modules/authorization.md#710-concurrencia-y-orden-de-bloqueos).

## Alcance
- `ETag` en `GET /api/nodes/{id}/acl` y en las respuestas de `PUT`/`DELETE /api/nodes/{id}/acl/entries/{principalType}/{principalId}`; `If-Match` opcional en ambas: si no coincide con `NodeAcl.Version` → `412 acl_version_mismatch`.
- **Doble lectura antes del commit** en `SetAce`, `RemoveAce` y `SetInheritance`: justo antes de confirmar, `IStorageQueries` vuelve a leer ancestros y propietario; si cambiaron, se deshace y se repite (`AncestorRecheckAttempts`; agotados, `503 authorization_busy`). Es la única llamada a otro módulo con la transacción abierta.
- **Orden de bloqueo**: con principal grupo, `FOR KEY SHARE` explícito sobre `UserGroup` antes de bloquear `NodeAcl`; la violación de FK por un grupo borrado a la vez (`23503`) → `404 principal_not_found`.
- `DeleteGroup` (0083) bloquea el grupo, después las filas `NodeAcl` afectadas en orden de `NodeId`, sube su `Version` y borra en cascada.

## Fuera de alcance
- Intercalados de la evaluación de permisos (0093).

## Criterios de aceptación
```gherkin
Escenario: edición concurrente
  Dado dos pestañas de "lucia" que leyeron GET /api/nodes/{fotos}/acl con el mismo ETag
  Cuando ambas envían PUT con If-Match de ese ETag
  Entonces la primera responde 200 o 201 y la segunda 412 acl_version_mismatch

Escenario: borrar un grupo cambia el ETag de las ACL afectadas
  Dado "Fotos" con una ACE de "Primos" y su ETag leído por "lucia"
  Cuando el superadmin borra "Primos" con confirm y "lucia" envía un PUT con If-Match de ese ETag
  Entonces el PUT responde 412 acl_version_mismatch

Escenario: borrar un grupo mientras se le concede una ACE
  Dado "lucia" detenida dentro de SetAce para "Primos"
  Cuando el superadmin borra "Primos" con confirm y SetAce continúa
  Entonces SetAce responde 404 principal_not_found y no queda ninguna ACE de "Primos"

Escenario: el Nodo se mueve mientras se concede
  Dado "pablo" con share en "Fotos/2026" solo por una ACE en "Fotos", detenido dentro de SetAce justo antes del commit
  Cuando "lucia" mueve "2026" fuera de "Fotos" con PATCH /api/nodes/{id} y SetAce continúa
  Entonces la doble lectura detecta el cambio, SetAce se repite con el camino nuevo y responde 403 node_action_denied

Escenario: permiso denegado con If-Match válido
  Dado "pablo" sin share en "Fotos" y el ETag actual
  Cuando envía un PUT con If-Match correcto
  Entonces responde 403 node_action_denied, no 412
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Barreras deterministas con PostgreSQL: los cuatro intercalados repetidos 20 veces sin `500` ni interbloqueos sin reintento |

## Notas de diseño
- La comprobación de permiso va antes de `If-Match` para no revelar la versión a quien no tiene `share`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
