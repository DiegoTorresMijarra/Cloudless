---
id: 0088
titulo: Validar los scopes de los Tokens en su emisión con token.issue por Nodo
epica: E3 Autorización
tipo: feature
tamaño: S
adrs: [ADR-0007, ADR-0008]
depende_de: [0030, 0078]
estado: pendiente
---

## Contexto
[Q24](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): en E1 cualquier usuario con sesión interactiva emite Tokens para sí mismo y solo se valida el formato de `scopeNodeIds`; E3 añade la comprobación de `token.issue` por Nodo en la emisión. Este issue la cierra. Ver [authorization.md §7.8](../../docs/modules/authorization.md#78-emisión-de-tokens-q24).

## Alcance
- Fachada `ITokenScopeValidator` en `Authorization.Contracts` con su implementación: cada `scopeNodeId` existe y está activo (si no, `InvalidScope`) y el emisor tiene `token.issue` sobre él con `IAuthorizationService` (si no, `Denied`).
- `IssueToken` (Identity, 0030) la llama antes de crear el Token: `InvalidScope` → `400 invalid_scope` con el id; `Denied` → `403 node_action_denied` con el id y auditoría `identity.access.denied`.
- Las `scopeActions` no se comparan con los permisos del emisor: la intersección se aplica en cada uso (0078).

## Fuera de alcance
- Scopes OAuth de clientes MCP (E8, Q25).

## Criterios de aceptación
```gherkin
Escenario: la propietaria emite un Token sobre su carpeta
  Dado "lucia" con sesión interactiva, propietaria de "Fotos"
  Cuando llama a POST /api/tokens con scopeNodeIds ["Fotos"] y scopeActions read
  Entonces responde 201

Escenario: permiso denegado sin token.issue
  Dado "pablo" con Allow = read en "Fotos"
  Cuando llama a POST /api/tokens con scopeNodeIds ["Fotos"]
  Entonces responde 403 node_action_denied con el id de "Fotos", se audita identity.access.denied y no se crea ningún Token

Escenario: Nodo inexistente o en la papelera
  Dado "lucia"
  Cuando emite un Token con un scopeNodeId que no existe o que está en la papelera
  Entonces responde 400 invalid_scope con ese id

Escenario: el Token no supera al emisor aunque pida más acciones
  Dado "pablo" con Allow = read y token.issue en "Fotos"
  Cuando emite un Token con scopeActions read y write sobre "Fotos" y lo usa en POST /api/nodes/{id}/folders sobre "Fotos"
  Entonces la emisión responde 201 y el uso responde 403 node_action_denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `IssueToken` con un fake de `ITokenScopeValidator`; el validador con fakes de `IStorageQueries` e `IAuthorizationService` |
| Integración | Emisión por HTTP con PostgreSQL y ACL real |
| Arquitectura | `Identity.Application` solo usa `Authorization.Contracts` |

## Notas de diseño
- No recortar `scopeActions` en la emisión es una decisión local: la intersección en cada uso ya garantiza que un Token nunca supera a su dueño y respeta los cambios posteriores de la ACL.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
