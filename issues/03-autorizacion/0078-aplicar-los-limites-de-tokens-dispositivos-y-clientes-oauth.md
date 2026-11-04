---
id: 0078
titulo: Aplicar los límites de Tokens, Dispositivos y clientes OAuth en la resolución definitiva
epica: E3 Autorización
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0008, ADR-0009]
depende_de: [0054, 0077]
estado: pendiente
---

## Contexto
ADR-0007: un Token nunca supera a su dueño (scopes ∩ usuario) y un Dispositivo actúa como su usuario limitado a su `DeviceRoot` y a los destinos de sus Jobs. Decisiones del usuario: los Tokens y los clientes OAuth de IA nunca ejercen `share`, `admin` ni `token.issue` ([Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); las Sesiones `Device` tampoco las ejercen, ni siquiera en su `DeviceRoot` ([Q49](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). `CurrentPrincipal.SessionKind` (0022) y la regla 3 de 0049 se conservan. Ver [authorization.md §5.1, paso 3, y tabla A](../../docs/modules/authorization.md#52-tablas-de-verdad).

## Alcance
- Filtros definitivos del paso 3 de §5.1, en este orden: acciones sensibles (Token, `OAuthClient` y `Device` → `Denied(SensitiveActionNotAllowed)`), alcance del Token (`ScopeActions` y subárbol de `ScopeNodeIds` con `IStorageQueries.IsInSubtreeAsync` → `OutOfTokenScope`), alcance del Dispositivo (`ListDeviceRootIdsAsync` ∪ raíces de los `IDeviceReachContributor` → `OutOfDeviceReach`); después, evaluación como el usuario propietario con la ACL (intersección real con lo que el usuario tiene por ACL, no solo por propiedad).
- Punto de extensión `IDeviceReachContributor` en `Authorization.Contracts`, sin implementaciones (E4 aportará los destinos de los Jobs).
- Sustituye los filtros conservados en 0077.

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
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla A de authorization.md §5.2 completa (tipo de principal × `SessionKind` × acción sensible × alcance) combinada con la tabla B |
| Integración | Principales reales de E1 (Sesión PWA, Sesión `OAuthClient` de prueba, Dispositivo vinculado, Token) contra endpoints de Storage con PostgreSQL |

## Notas de diseño
- Q49 resuelta por el usuario: regla firme, la Sesión `Device` no ejerce acciones sensibles en ningún Nodo, tampoco en su `DeviceRoot` (ya lo hacía la política provisional de 0049).
- La decisión sobre una acción sensible no consulta la ACL: se deniega antes (no revela si el usuario la tendría).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
