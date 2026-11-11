---
id: 0263
titulo: Gestionar las conexiones de IA del usuario por la API
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0035, ADR-0008]
depende_de: [0260]
estado: pendiente
---

## Contexto
El usuario tiene que poder ver, reducir, ampliar y revocar lo que concedió a cada cliente de IA, con efecto inmediato. Ver [identity.md §15.5](../../docs/modules/identity.md#155-conexiones-de-ia).

## Alcance
- `GET /api/me/connections`, `PUT /api/me/connections/{grantId}` (con `If-Match`; alcance y `requireOutOfBandApproval`, U3) y `DELETE /api/me/connections/{grantId}`, solo con Sesión `Pwa`.
- Validación del alcance como en el consentimiento (0260). Revocar revoca también las Sesiones de ese usuario con ese cliente.
- Rutas de los Nodos recortadas como las migas; Nodos que ya no existen marcados `missing`.
- Auditoría `identity.client_grant.updated` y `identity.client_grant.revoked`.

## Fuera de alcance
- Pantalla (0294). Tokens de IA (siguen en `/api/tokens`, E1).

## Criterios de aceptación
```gherkin
Escenario: listar
  Dado "ana" con concesiones a "cli-ia" y "cli-notas"
  Cuando pide GET /api/me/connections con su Sesión Pwa
  Entonces recibe las dos con cliente, alcance, rutas, lastUsedAt, activeSessions y version

Escenario: reducir el alcance
  Dado la concesión de "cli-ia" con [read, write] en la versión 2
  Cuando "ana" envía PUT con If-Match "2" y scopeActions [read]
  Entonces responde 200 con version 3, se audita identity.client_grant.updated con antes y después, y la siguiente llamada de "cli-ia" con write recibe node_action_denied

Escenario: exigir aprobación fuera de banda
  Cuando "ana" envía PUT con If-Match y requireOutOfBandApproval true
  Entonces responde 200 y el CurrentPrincipal de la siguiente petición de "cli-ia" lleva RequireOutOfBandApproval true (su efecto en las tools lo prueba 0284)

Escenario: revocar
  Cuando "ana" envía DELETE sobre la concesión de "cli-ia"
  Entonces responde 204, las Sesiones de "ana" con "cli-ia" quedan revocadas y su access token recibe 401

Escenario: concesión de otro usuario
  Dado una concesión de "luis"
  Cuando "ana" (o el superadmin) envía PUT o DELETE sobre ella
  Entonces responde 404 grant_not_found y se audita identity.access.denied

Escenario: un Token o un cliente OAuth intenta gestionarlas
  Dado un Token de IA de "ana"
  Cuando llama a GET /api/me/connections
  Entonces responde 403 interactive_session_required

Escenario: sin If-Match o con versión vieja
  Cuando "ana" envía PUT sin If-Match o con la versión 1
  Entonces responde 428 grant_version_required o 412 grant_version_mismatch

Escenario: Nodo que ya no existe
  Dado una concesión con un Nodo purgado
  Cuando "ana" lista sus conexiones
  Entonces ese Nodo aparece como {id, missing: true}
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Casos de uso con fakes: dueño, ajeno, versión, alcance inválido |
| Integración | Endpoints con PostgreSQL y OpenIddict; efecto inmediato de reducir y revocar sobre una Sesión viva |

## Notas de diseño
- El superadmin no gestiona conexiones ajenas: para cortar un cliente, lo deshabilita (§6.8) **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
