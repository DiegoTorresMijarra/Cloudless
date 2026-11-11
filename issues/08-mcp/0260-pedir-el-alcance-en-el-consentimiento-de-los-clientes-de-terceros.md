---
id: 0260
titulo: Pedir el alcance de carpetas y acciones en el consentimiento de los clientes de terceros
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0035, ADR-0008, ADR-0024]
depende_de: [0088, 0259]
estado: pendiente
---

## Contexto
Con [Q25](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) el consentimiento de E1 (0032) deja de ser un sí o un no: el usuario elige las carpetas (Nodos) y las acciones que concede al cliente, con las reglas de emisión de un Token de IA. Se aplica a todos los clientes de terceros, también a los que solo piden `dc.api` (decisión del usuario U6, 2026-11-11; resuelve [Q115](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). El consentimiento también elige «exigir aprobación fuera de banda» (U3) y guarda los scopes consentidos (`GrantedScopes`, N2). Ver [identity.md §15.2](../../docs/modules/identity.md#152-consentimiento-con-selección-de-alcance). **A revisar con S2** (registro de clientes).

## Alcance
- `GET /api/auth/consent/{requestId}` (cookie `__Host-dc.auth`): cliente (`clientId`, `displayName`, `redirectHost`, quién lo registró y cuándo), scopes y recurso pedidos, y la concesión vigente si existe (con nombres y rutas recortadas).
- `POST /api/auth/consent` gana `scopeNodeIds[]`, `scopeActions[]`, `requireOutOfBandApproval?` (por defecto `false`) e `ifMatch?`; valida con `ITokenScopeValidator` (0088) y las reglas de `ClientGrant`; crea o actualiza la concesión y emite el código con `dc_grant`.
- Consentimiento **recordado** mientras la concesión siga vigente y los scopes pedidos sean un subconjunto de los ya consentidos.
- Auditoría `identity.client_grant.created`, `identity.client_grant.updated` (alcance antes y después) e `identity.consent.denied`.

## Fuera de alcance
- La pantalla (0293). `dc.mcp` y `resource` (0261).

## Criterios de aceptación
```gherkin
Escenario: consentir con alcance
  Dado "ana" autenticada en el flujo de autorización de "cli-ia" y propietaria del Espacio "Casa" con la carpeta "Fotos"
  Cuando envía POST /api/auth/consent con approve true, scopeNodeIds [Fotos] y scopeActions [read, history]
  Entonces se crea la concesión, el cliente recibe un código canjeable por una Sesión OAuthClient con dc_grant y se audita identity.client_grant.created con el alcance

Escenario: datos del consentimiento
  Dado una solicitud de autorización de "cli-ia", registrado por el superadmin "root" el 2026-11-01 con redirect https://ia.example.org/cb
  Cuando la PWA pide GET /api/auth/consent/{requestId}
  Entonces recibe displayName, clientId, redirectHost "ia.example.org", registeredBy "root" y registeredAt

Escenario: sin alcance
  Dado la misma solicitud
  Cuando "ana" aprueba sin scopeNodeIds
  Entonces responde 400 grant_scope_required y no se emite código

Escenario: acción sensible
  Cuando "ana" aprueba con scopeActions [read, share]
  Entonces responde 400 forbidden_scope_action

Escenario: carpeta sin token.issue
  Dado "ana" con una ACE read sobre la carpeta "Docs" de "luis" sin token.issue
  Cuando aprueba con scopeNodeIds [Docs]
  Entonces responde 403 node_action_denied y se audita identity.access.denied

Escenario: carpeta que no puede leer
  Dado una carpeta de "luis" sin ninguna ACE para "ana"
  Cuando aprueba con ese nodeId
  Entonces responde 404 node_not_found, igual que un Nodo inexistente

Escenario: consentimiento recordado
  Dado una concesión vigente de "ana" con "cli-ia" para openid y dc.api
  Cuando "cli-ia" vuelve a pedir autorización con openid y dc.api
  Entonces se emite el código sin redirigir a /consent

Escenario: el cliente pide un scope que no está en GrantedScopes
  Dado esa concesión con GrantedScopes [openid, dc.api]
  Cuando "cli-ia" pide además offline_access
  Entonces se redirige a /consent con la concesión vigente como punto de partida y, al aprobar, GrantedScopes pasa a [openid, dc.api, offline_access]

Escenario: exigir aprobación fuera de banda
  Cuando "ana" aprueba con requireOutOfBandApproval true
  Entonces la concesión lo guarda y el CurrentPrincipal de sus Sesiones lleva RequireOutOfBandApproval true

Escenario: edición concurrente
  Dado la concesión en la versión 3 y otra pestaña que ya la pasó a la 4
  Cuando "ana" aprueba con ifMatch 3
  Entonces responde 412 grant_version_mismatch

Escenario: solicitud de otro usuario
  Dado una solicitud de autorización iniciada por "luis"
  Cuando "ana" pide GET /api/auth/consent/{requestId} con su cookie
  Entonces responde 404 consent_request_invalid
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Validación del alcance (tabla de errores), creación frente a actualización, recordado |
| Integración | Flujo completo de autorización con PKCE y consentimiento con alcance contra OpenIddict y PostgreSQL; `404` frente a `403` |

## Notas de diseño
- Cambio de E8 sobre 0032: el consentimiento crea la concesión; la nota de cambio está en ese issue.
- El cliente se identifica en pantalla por `client_id` y dominio de la `redirect_uri`, no solo por su nombre (consentimiento engañoso).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
