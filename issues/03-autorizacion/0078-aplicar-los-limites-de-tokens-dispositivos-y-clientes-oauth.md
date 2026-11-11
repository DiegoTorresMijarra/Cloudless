---
id: 0078
titulo: Aplicar los límites de Tokens, Dispositivos y clientes OAuth en la resolución definitiva
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0008, ADR-0009, ADR-0023, ADR-0025]
depende_de: [0054, 0077]
estado: pendiente
---

## Contexto
ADR-0007: un Token nunca supera a su dueño (scopes ∩ usuario) y un Dispositivo actúa como su usuario limitado a su `DeviceRoot` y a los destinos de sus Jobs. Decisiones del usuario: los Tokens y los clientes OAuth de IA nunca ejercen `share`, `admin` ni `token.issue` ([Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); las Sesiones `Device` tampoco las ejercen, ni siquiera en su `DeviceRoot` ([Q49](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). `CurrentPrincipal.SessionKind` (0022) y la regla 3 de 0049 se conservan. Ver [authorization.md §5.1, paso 3, y tabla A](../../docs/modules/authorization.md#52-tablas-de-verdad).

## Alcance
- Filtros definitivos del paso 3 de §5.1, en este orden: acciones sensibles (Token, `OAuthClient` y `Device` → `Denied(SensitiveActionNotAllowed)`), alcance del Token (`ScopeActions` y subárbol de `ScopeNodeIds` con `IStorageQueries.IsInSubtreeAsync` → `OutOfTokenScope`), alcance del Dispositivo (`ListDeviceRootIdsAsync` ∪ raíces de los `IDeviceReachContributor` → `OutOfDeviceReach`); después, evaluación como el usuario propietario con la ACL (intersección real con lo que el usuario tiene por ACL, no solo por propiedad).
- Punto de extensión `IDeviceReachContributor` en `Authorization.Contracts`, sin implementaciones (E4 aportará los destinos de los Jobs).
- Sustituye los filtros conservados en 0077.
- **Admins** (decisión del usuario en la revisión del PR #8, [ADR-0023](../../docs/adr/0023-precisiones-de-e3-al-modelo-de-autorizacion.md)): la base `AdminAssignment` (asignación explícita del Espacio o por su propietario, Q53) solo vale en una Sesión `Pwa`. Un Token, una Sesión `OAuthClient` o un Dispositivo de un admin pasan los filtros y se evalúan solo con la propiedad del Espacio, sus ACEs y sus scopes, nunca con el paso 6 de §5.1.
- **Superadmin** (decisión del usuario en [Q70](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; [ADR-0025](../../docs/adr/0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)): igual que el admin, su control total (base `Superadmin`, paso 4 de §5.1) solo vale en una Sesión `Pwa`. Un Token, una Sesión `OAuthClient` o un Dispositivo del superadmin se evalúan con la propiedad, la ACL y sus scopes, como los de cualquier usuario, y no auditan `storage.superadmin.access`.

## Fuera de alcance
- Validación de los scopes al emitir un Token (0088). Aprobación humana de acciones sensibles pedidas por una IA (E8). Destinos de Jobs (E4).

## Criterios de aceptación
```gherkin
Escenario: un Token no supera a su dueño
  Dado "pablo" con una ACE en "Fotos" de Allow = read y un Token de "pablo" con ScopeNodeIds ["Fotos"] y ScopeActions read y write
  Cuando el Token llama a POST /api/nodes/{id}/folders sobre "Fotos"
  Entonces responde 403 node_action_denied y se audita storage.access.denied

Escenario: un Token dentro de su alcance
  Dado el mismo Token
  Cuando llama a GET /api/nodes/{id} sobre "Fotos/2026"
  Entonces responde 200

Escenario: una Sesión Device no ejerce acciones sensibles (Q49)
  Dado un Dispositivo de "lucia", propietaria del Espacio, y su DeviceRoot "Móvil"
  Cuando se autoriza share, admin o token.issue sobre "Móvil" con su Sesión Device
  Entonces las tres decisiones son Denied con SensitiveActionNotAllowed, y write sobre "Móvil/DCIM" es Allowed

Escenario: un cliente OAuth no comparte aunque su usuario sea propietario
  Dado una Sesión OAuthClient de "lucia"
  Cuando se autoriza share sobre "Fotos"
  Entonces es Denied con SensitiveActionNotAllowed y read sobre "Fotos" es Allowed

Escenario: Dispositivo fuera de su alcance
  Dado un Dispositivo de "lucia" con un único DeviceRoot "Móvil"
  Cuando se autoriza read sobre "Fotos"
  Entonces es Denied con OutOfDeviceReach

Escenario: raíz adicional aportada por un contributor
  Dado un IDeviceReachContributor de prueba que añade "Fotos" al alcance del Dispositivo
  Cuando se autoriza write sobre "Fotos/2026" con la Sesión Device
  Entonces es Allowed

Escenario: Dispositivo de un usuario sin permisos en el destino
  Dado un Dispositivo de "pablo" cuyo IDeviceReachContributor de prueba añade "Fotos", sin ACE de "pablo" en "Fotos"
  Cuando se autoriza write sobre "Fotos"
  Entonces es Denied con NoAce

Escenario: el Token de un admin no usa su asignación
  Dado "marta" (admin) con el usuario "lucia" y el Espacio "Viajes" asignados, sin ACEs, y un Token de "marta" con ScopeNodeIds [raíz del Espacio personal de "lucia", raíz de "Viajes"] y ScopeActions read
  Cuando el Token llama a GET /api/nodes/{id} sobre cualquiera de las dos raíces
  Entonces responde 403 node_action_denied (Denied con NoAce) y no se audita authorization.admin.access; con la Sesión Pwa de "marta" las dos responden 200

Escenario: el Dispositivo y el cliente OAuth de un admin tampoco la usan
  Dado "marta" con "lucia" asignada, un Dispositivo de "marta" cuyo IDeviceReachContributor de prueba añade la raíz del Espacio personal de "lucia", y una Sesión OAuthClient de "marta"
  Cuando se autoriza read sobre esa raíz con cada uno
  Entonces ambos son Denied con NoAce

Escenario: el Token, el cliente OAuth y el Dispositivo del superadmin no usan su rol (Q70)
  Dado el superadmin sin ACEs en el Espacio "Lucía", un Token suyo con ScopeNodeIds [raíz de "Lucía"] y ScopeActions read, una Sesión OAuthClient suya y un Dispositivo suyo cuyo IDeviceReachContributor de prueba añade la raíz de "Lucía"
  Cuando cada uno pide read sobre "Fotos" del Espacio "Lucía" (el Token por GET /api/nodes/{id})
  Entonces el Token recibe 403 node_action_denied, la Sesión OAuthClient y el Dispositivo son Denied con NoAce, y no se audita storage.superadmin.access; con la Sesión Pwa del superadmin responde 200 y se audita storage.superadmin.access

Escenario: el Token del superadmin con una ACE que le da acceso (Q70)
  Dado una ACE del superadmin en "Fotos" del Espacio "Lucía" con Allow = read y el mismo Token
  Cuando el Token llama a GET /api/nodes/{id} sobre "Fotos/2026"
  Entonces responde 200 (decisión con Basis = Acl) y no se audita storage.superadmin.access
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla A de authorization.md §5.2 completa (tipo de principal × `SessionKind` × acción sensible × alcance) combinada con la tabla B |
| Integración | Principales reales de E1 (Sesión PWA, Sesión `OAuthClient` de prueba, Dispositivo vinculado, Token) contra endpoints de Storage con PostgreSQL |

## Notas de diseño
- **Cambio de E8** (2026-11-11, Q25, [ADR-0035](../../docs/adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md)): el filtro de alcance (paso 3.2) se aplica también a las Sesiones `OAuthClient`, con el alcance de su concesión y `Denied(OutOfClientGrant)`; lo implementa [0262](../08-mcp/0262-aplicar-el-alcance-de-la-concesion-en-authorization.md) ([authorization.md §16.1](../../docs/modules/authorization.md#161-alcance-de-las-sesiones-oauthclient)). Los escenarios de este issue no cambian.
- Q49 resuelta por el usuario: regla firme, la Sesión `Device` no ejerce acciones sensibles en ningún Nodo, tampoco en su `DeviceRoot` (ya lo hacía la política provisional de 0049).
- La decisión sobre una acción sensible no consulta la ACL: se deniega antes (no revela si el usuario la tendría).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
