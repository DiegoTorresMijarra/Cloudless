---
id: 0077
titulo: Sustituir la política provisional de IAuthorizationService por la resolución con ACL heredable
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0002, ADR-0017, ADR-0023, ADR-0025]
depende_de: [0049, 0052, 0075, 0076]
estado: pendiente
---

## Contexto
E2 creó el puerto definitivo `IAuthorizationService` con una implementación provisional (issue 0049, [storage.md §5.1](../../docs/modules/storage.md#51-autorización-en-e2-provisional)). Decisión del usuario en [Q37](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): E3 la sustituye **sin tocar a los llamantes**. Además cierra el riesgo aceptado de E2: un `admin` dejaba ver los Espacios de cualquier `user` sin auditoría; ahora solo accede a los Espacios asignados y ese acceso se audita. Ver [authorization.md §5](../../docs/modules/authorization.md#5-algoritmo-de-resolución).

## Alcance
- Nueva implementación de `IAuthorizationService.AuthorizeAsync` en `Authorization.Application` sobre `AccessEvaluator` (0075), con los pasos de §5.1: ubicación con `IStorageQueries`, filtros por tipo de principal (en este issue se **conservan tal cual** las reglas de Token, Dispositivo y cliente OAuth de 0049; 0078 las sustituye por las definitivas), superadmin, propietario, admin asignado (`IAdminAssignmentRepository`: asignación `(admin, Espacio)` o, de forma dinámica, `(admin, usuario)` al propietario actual del Espacio si tiene rol `user`, leído con `IIdentityQueries`; [Q53](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta, [ADR-0023](../../docs/adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)) y ACL.
- La regla 6 provisional («`admin` sobre Espacios de usuarios `user`») **desaparece**: un admin sin asignación se evalúa por ACL como cualquier usuario.
- El paso 6 (admin asignado) solo se aplica cuando el principal es el usuario admin en una Sesión `Pwa` (decisión del usuario en la revisión del PR #8, ADR-0023); sus Tokens, Sesiones `OAuthClient` y Dispositivos nunca obtienen base `AdminAssignment`. Igual el paso 4 (superadmin): solo con una Sesión `Pwa` del superadmin; sus Tokens, Sesiones `OAuthClient` y Dispositivos nunca obtienen base `Superadmin` (decisión del usuario en [Q70](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; [ADR-0025](../../docs/adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)). Los escenarios de esos principales están en 0078.
- `AuthorizationBusyException` nueva en `Authorization.Contracts`. Ninguna llamada a `AuthorizeAsync` cambia; se añade su traducción en dos sitios compartidos: el manejador de errores de `DeviceCloud.Api` (`503 authorization_busy` con `Retry-After`) y el envoltorio común de las fachadas de `IStorageIngestion` (resultado `Busy`, el mismo que E2 promete para reintentos agotados).
- Lectura consistente de §5.4: ancestros antes y después de la instantánea de la ACL (`ReadSnapshotAsync`), con `AncestorRecheckAttempts`; agotados, `AuthorizationBusyException` → `503 authorization_busy` con `Retry-After` en la API.
- `AuthorizationDecision.Allowed` gana la propiedad `Basis` (aditiva); `AuditAsSuperadmin` conserva el significado de E2. `Denied` usa los motivos de §3.2.
- Caché por petición `IAuthorizationRequestCache` (*scoped*) de §5.5.
- Auditoría del acceso privilegiado del admin: `authorization.admin.access` con `SpaceId`, acción, Nodo y `Details.via` (`space` u `owner`) (Authorization la escribe; la agregación llega con 0089).
- Constantes `AuthorizationAuditActions` en `Authorization.Contracts`.
- Se retira la implementación provisional; su suite de tests de 0049 se conserva como regresión (salvo la regla 6 y la base `Superadmin` fuera de la Sesión `Pwa`, que cambian a propósito).

## Fuera de alcance
- Filtros definitivos de Token, Dispositivo y Sesiones (0078). API de ACL (0084). Agregación de auditoría (0089). `IAuthorizationQueries` (0086, 0094).

## Criterios de aceptación
```gherkin
Escenario: una ACE de grupo da acceso de lectura
  Dado "pablo" con rol user, miembro de "Familia", y en "Fotos" del Espacio "Lucía" una ACE de "Familia" con Allow = read (fixture en BD)
  Cuando "pablo" llama a GET /api/nodes/{id} sobre "Fotos/2026"
  Entonces responde 200

Escenario: permiso denegado sin ACE
  Dado "pablo" sin ninguna ACE en el Espacio "Lucía"
  Cuando llama a GET /api/nodes/{id} sobre "Fotos"
  Entonces responde 403 node_action_denied y se audita storage.access.denied

Escenario: el propietario es inmune a deny
  Dado una ACE de "lucia" en "Fotos" con Deny = read (fixture en BD)
  Cuando "lucia", propietaria del Espacio, llama a GET /api/nodes/{id} sobre "Fotos"
  Entonces responde 200

Escenario: un admin sin asignación ya no ve Espacios ajenos
  Dado "marta" con rol admin sin asignación al Espacio "Lucía" ni a su propietaria "lucia", y sin ACEs en él
  Cuando llama a GET /api/nodes/{id} sobre "Fotos"
  Entonces responde 403 node_action_denied

Escenario: el admin asignado accede y se audita
  Dado "marta" con rol admin y una AdminAssignment al Espacio "Lucía" (fixture en BD)
  Cuando llama a GET /api/nodes/{id} sobre "Fotos"
  Entonces responde 200 y se audita authorization.admin.access con el SpaceId del Espacio

Escenario: la asignación de un usuario da acceso a sus Espacios (Q53)
  Dado "marta" con rol admin, una AdminAssignment al usuario "lucia" (rol user) y una ACE de "marta" con Deny = read en "Fotos" del Espacio personal de "lucia" (fixtures en BD)
  Cuando "marta" llama a GET /api/nodes/{id} sobre "Fotos" y sobre el DeviceRoot del móvil de "lucia"
  Entonces ambas responden 200 (el admin asignado es inmune a deny) y se audita authorization.admin.access con Details.via = owner

Escenario: el acceso por propietario se pierde al cambiar el propietario o retirar la asignación (Q53)
  Dado "marta" con acceso al Espacio compartido "Viajes" porque su propietaria "lucia" le está asignada
  Cuando se cambia en BD el propietario de "Viajes" a "jorge" (no asignado a "marta"), o se retira la asignación de "lucia" (fixtures)
  Entonces la siguiente petición de "marta" sobre "Viajes" responde 403 node_action_denied

Escenario: el propietario deja de tener rol user (Q53)
  Dado "marta" con una AdminAssignment al usuario "lucia" y "lucia" promovida a admin (asignación inerte)
  Cuando "marta" llama a GET /api/nodes/{id} sobre un Nodo del Espacio personal de "lucia"
  Entonces responde 403 node_action_denied

Escenario: superadmin en Sesión Pwa sin cambios respecto a E2
  Dado el superadmin y el Espacio "Lucía"
  Cuando llama a GET /api/nodes/{id} sobre "Fotos" con su Sesión Pwa
  Entonces responde 200 y se audita storage.superadmin.access

Escenario: una revocación se aplica en la siguiente petición
  Dado "pablo" con una ACE de Allow = read en "Fotos" que se borra en BD tras una primera lectura correcta
  Cuando "pablo" vuelve a llamar a GET /api/nodes/{id} sobre "Fotos"
  Entonces responde 403 node_action_denied

Escenario: el contrato no cambia para los llamantes
  Dado la suite de tests de 0049
  Cuando se ejecuta contra la nueva implementación
  Entonces pasa entera salvo los casos de la regla 6 provisional y los de Tokens, Sesiones OAuthClient o Dispositivos del superadmin en Espacios ajenos sin ACEs (Q70), que ahora esperan Denied, y las llamadas a AuthorizeAsync de Storage e Identity no cambian
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Orquestación con fakes: orden de los pasos, doble lectura de ancestros con reintento y agotamiento, caché por petición (una sola consulta para decisiones repetidas; `Clear()` la vacía), auditoría del admin asignado |
| Integración | Endpoints reales de Storage (0052) con PostgreSQL y principales reales de E1; ACL en BD por fixture; ningún llamante de `IAuthorizationService` cambia (diff de los proyectos de Storage vacío salvo registro en DI) |
| Arquitectura | Authorization solo referencia `Identity.Contracts`, `Storage.Contracts` y `Audit.Contracts` |

## Notas de diseño
- Las denegaciones las sigue auditando el llamante (`storage.access.denied`); Authorization no duplica la entrada (authorization.md §8.2).
- Se recomienda llamar a `AuthorizeAsync` fuera de la transacción del llamante (§7.10); no toma bloqueos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
