---
id: 0049
titulo: Autorizar acciones sobre Nodos con una política provisional detrás de IAuthorizationService
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0008]
depende_de: [0020, 0022, 0030, 0044, 0048]
estado: pendiente
---

## Contexto
ADR-0007 sitúa la autorización detrás de `IAuthorizationService`, pero la ACL, los grupos y `AdminAssignment` son de E3. E2 necesita decidir ya quién puede leer, escribir o administrar un Nodo. Este issue crea el puerto definitivo y una implementación provisional con las reglas de [storage.md §5.1](../../docs/modules/storage.md#51-autorización-en-e2-provisional), decisión del usuario en [Q37](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta). E3 sustituye la implementación sin cambiar el contrato ni a los llamantes. Riesgo aceptado hasta E3: un `admin` ve y administra los Espacios de cualquier usuario `user` sin que ese acceso se audite.

## Alcance
- `IAuthorizationService` y `AuthorizationDecision` en `DeviceCloud.Authorization.Contracts`.
- Implementación provisional en `Authorization.Application`/`Infrastructure`, que usa solo `Storage.Contracts` (`IStorageQueries`: ubicación del Nodo, ancestros, subárbol, `DeviceRoot` del Dispositivo) e `Identity.Contracts` (`IIdentityQueries`: rol del propietario). Reglas, en orden: Token (acción en `ScopeActions` y Nodo en el subárbol de `ScopeNodeIds`, después como su usuario), Dispositivo (`share`, `admin` y `token.issue` denegadas siempre, también en su `DeviceRoot`, por [Q49](../../docs/research/04-handoff-especificador.md#preguntas-abiertas); el resto como su usuario, solo en el subárbol de sus `DeviceRoot`), cliente OAuth (`SessionKind = OAuthClient`: `share`, `admin` y `token.issue` denegadas siempre por [Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas); el resto como su usuario), `superadmin`, propietario del Espacio, `admin` sobre Espacios de sí mismo o de usuarios `user`, denegado.
- `IStorageQueries` en `Storage.Contracts` con su implementación (sobre 0044): `GetNodeLocationAsync`, `GetAncestorIdsAsync`, `IsInSubtreeAsync` y `ListDeviceRootIdsAsync`. `GetUserStorageSummaryAsync` lo añade 0056.
- `StorageAdministrationPolicy` para las operaciones globales (sesión interactiva; `superadmin` sobre todo; `admin` sobre Espacios y usuarios cuyo propietario tiene rol `user`).
- Denegación: `403 node_action_denied` en los endpoints de Nodos (y `space_not_manageable` / `user_not_manageable` en las operaciones globales).
- Constantes `StorageAuditActions` en `Storage.Contracts` y registro de `storage.access.denied` y `storage.superadmin.access`.
- Sin endpoint público propio: se prueba con un endpoint de prueba que registra el harness de integración.

## Fuera de alcance
- ACL heredable, grupos, `AdminAssignment` y caché de decisiones (E3). Destinos de Jobs para Dispositivos (E4). Validación de `token.issue` en la emisión de Tokens (Q24, E3).

## Criterios de aceptación
```gherkin
Escenario: el propietario puede todo en su Espacio
  Dado "lucia" propietaria del Espacio "Lucía" con la carpeta "Fotos"
  Cuando se autoriza a "lucia" la acción "delete" sobre "Fotos"
  Entonces la decisión es Allowed

Escenario: permiso denegado a otro usuario
  Dado "pablo" con rol user sin relación con el Espacio "Lucía"
  Cuando el endpoint de prueba pide "read" sobre "Fotos" en nombre de "pablo"
  Entonces responde 403 node_action_denied y se audita storage.access.denied

Escenario: Token fuera de su alcance
  Dado un Token de "lucia" con ScopeNodeIds ["Fotos"] y ScopeActions ["read"]
  Cuando se autoriza "write" sobre "Fotos" o "read" sobre la carpeta hermana "Docs"
  Entonces ambas decisiones son Denied

Escenario: Token dentro de su alcance
  Dado el mismo Token
  Cuando se autoriza "read" sobre "Fotos/2026/a.jpg"
  Entonces la decisión es Allowed

Escenario: Dispositivo fuera de su DeviceRoot
  Dado un Dispositivo de "lucia" cuyo único DeviceRoot es "Móvil" (creado con el harness de tests)
  Cuando se autoriza "write" sobre "Fotos"
  Entonces la decisión es Denied, y sobre "Móvil/DCIM" es Allowed

Escenario: un Dispositivo no comparte ni administra su DeviceRoot (Q49)
  Dado un Dispositivo de "lucia", propietaria del Espacio "Lucía", cuyo DeviceRoot es "Móvil" (creado con el harness de tests)
  Cuando el endpoint de prueba pide "share", "admin" o "token.issue" sobre "Móvil" en su nombre
  Entonces responde 403 node_action_denied, se audita storage.access.denied, y "write" sobre "Móvil/DCIM" es Allowed

Escenario: un cliente OAuth no administra ni comparte
  Dado una Sesión OAuthClient de "lucia", propietaria del Espacio "Lucía"
  Cuando el endpoint de prueba pide "admin" o "share" sobre "Fotos" en su nombre
  Entonces responde 403 node_action_denied, se audita storage.access.denied, y "read" sobre "Fotos" es Allowed

Escenario: superadmin en un Espacio ajeno
  Dado el superadmin y el Espacio "Lucía"
  Cuando se autoriza "read" sobre "Fotos"
  Entonces la decisión es Allowed y se audita storage.superadmin.access

Escenario: admin sobre el Espacio de otro admin
  Dado un admin y un Espacio cuyo propietario es otro admin
  Cuando se autoriza "read"
  Entonces la decisión es Denied

Escenario: Token con un scopeNodeId inexistente
  Dado un Token cuyo ScopeNodeIds contiene un id que no existe
  Cuando se autoriza cualquier acción sobre cualquier Nodo fuera de sus otros scopes
  Entonces la decisión es Denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla de verdad completa: tipo de principal (incluidas las Sesiones `OAuthClient` y `Device`) × rol × relación con el Espacio × acción × Nodo dentro/fuera del alcance |
| Integración | Decisiones con PostgreSQL y principales reales de E1 (sesión PWA, Dispositivo vinculado, Token) contra un endpoint de prueba |
| Arquitectura | La implementación provisional solo referencia `Storage.Contracts` e `Identity.Contracts`; Storage solo referencia `Authorization.Contracts` |

## Notas de diseño
- `Authorization.Application` → `Storage.Contracts` y `Storage.Application` → `Authorization.Contracts`: no hay ciclo de proyectos (los `Contracts` no referencian nada).
- 403 y no 404 cuando el principal no puede ver el Nodo (plantilla de issue y E1); decisión local registrada.

- **Nota de cambio (E6, decisión del usuario U1, 2026-11-09)**: la API REST de Nodos y Storage se cierra a las Sesiones `Device` (`403 session_kind_not_allowed`, issue [0217](../06-agente-pc/0217-cerrar-la-api-rest-de-nodos-y-storage-a-las-sesiones-device.md)). Los escenarios de este issue con un Dispositivo prueban `IAuthorizationService` (que no cambia); si el endpoint de prueba cuelga de un grupo de rutas de Storage, la Sesión `Device` recibirá ese `403` antes de autorizar. Ver [storage.md §13.1](../../docs/modules/storage.md#131-api-rest-de-storage-cerrada-a-las-sesiones-device-u1).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
