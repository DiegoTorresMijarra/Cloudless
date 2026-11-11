---
id: 0259
titulo: Modelar la concesión de cliente y cargar su alcance en cada Sesión OAuthClient
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0035, ADR-0008, ADR-0024]
depende_de: [0024, 0030, 0032]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q25](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11): un cliente OAuth de IA tiene el alcance (carpetas y acciones) que el usuario elige en el consentimiento, como un Token de IA. Ese alcance se guarda en una **concesión de cliente** por usuario y cliente y se lee en cada petición. Ver [identity.md §15.1 y §15.4](../../docs/modules/identity.md#151-concesión-de-cliente-q25) y [ADR-0035](../../docs/adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md). **A revisar con S2**: depende de 0032, que sigue condicionado a los spikes 0003 y 0004.

## Alcance
- Agregado `ClientGrant` (Identity.Domain) con sus reglas: `ScopeNodeIds` no vacío y como mucho `Identity:ClientGrantMaxNodes` (50); `ScopeActions` no vacío, del catálogo de ADR-0007, sin `share`, `admin` ni `token.issue`; `GrantedScopes` (scopes OAuth consentidos, N2); `RequireOutOfBandApproval` (U3); una vigente por (usuario, cliente); `Version` para concurrencia optimista.
- `Token` gana `RequireOutOfBandApproval` (decisión del usuario U3, 2026-11-11): `POST /api/tokens` acepta `requireOutOfBandApproval`, `true` por defecto para `kind = ai` (se ignora en `api_key`); `PATCH /api/tokens/{id}` `{requireOutOfBandApproval}` para el propietario en Sesión `Pwa`, auditado `identity.token.updated`. La pantalla es 0301.
- **Migración** (decisión del usuario U6, 2026-11-11): las Sesiones `OAuthClient` de clientes de terceros sin concesión (las de E1) se revocan al aplicar la migración, con `identity.session.revoked` agregado (`reason = grant_migration`); su cliente vuelve a consentir.
- Puerto `IClientGrantRepository` y su adaptador EF Core en el esquema `identity` (índice único parcial `(UserId, ClientId) WHERE RevokedAt IS NULL`), con migración.
- Claim `dc_grant` en los access tokens de las Sesiones `OAuthClient` de terceros y propiedad en la autorización de OpenIddict.
- `ValidateSessionAsync`: para `OAuthClient`, exige concesión vigente del mismo usuario y cliente; devuelve `GrantScope` en el `SessionSubject`; actualiza `LastUsedAt` como mucho una vez por minuto.
- `CurrentPrincipal` (Identity.Contracts, aditivo): `ClientId?`, `GrantId?`, `RequireOutOfBandApproval`, `CredentialExpiresAt?` y `Scope` también para `OAuthClient`.
- `IIdentityQueries.GetAiCredentialPrincipalAsync(AiCredentialRef)` (aditivo): principal actual de un Token `Ai` o de una concesión vigente, o `null`.
- Revocación en cascada: desactivar el usuario y deshabilitar el cliente revocan sus concesiones; revocar una concesión revoca las Sesiones de ese usuario con ese cliente. Eventos `ClientGrantRevoked` y `OAuthClientDisabled`; auditoría `identity.client_grant.revoked`.

## Fuera de alcance
- Crear la concesión desde el consentimiento (0260), `dc.mcp` y la audiencia (0261), el filtro en Authorization (0262), la API de conexiones (0263).

## Criterios de aceptación
```gherkin
Escenario: la Sesión lleva el alcance de su concesión
  Dado "ana" con una concesión al cliente "cli-ia" con ScopeNodeIds [Fotos] y ScopeActions [read]
  Y una Sesión OAuthClient de "ana" con "cli-ia" ligada a esa concesión
  Cuando el harness construye el CurrentPrincipal de un access token de esa Sesión
  Entonces SessionKind es OAuthClient, ClientId es "cli-ia", GrantId es el de la concesión y Scope es [Fotos] con [read]

Escenario: el cambio de alcance se aplica en la petición siguiente
  Dado esa Sesión y un access token ya emitido
  Cuando la concesión pasa a ScopeActions [read, write] (fixture en BD)
  Entonces la siguiente petición con el mismo access token construye Scope con [read, write]

Escenario: concesión revocada
  Dado esa Sesión
  Cuando la concesión se revoca
  Entonces la Sesión queda revocada, su refresh token falla con invalid_grant, su access token recibe 401, se audita identity.client_grant.revoked y se publica ClientGrantRevoked

Escenario: Sesión de terceros sin concesión
  Dado una autorización de OpenIddict de un cliente de terceros sin dc_grant (fixture)
  Cuando se valida su access token
  Entonces responde 401 y la Sesión se revoca

Escenario: acción sensible en una concesión
  Dado el dominio
  Cuando se crea una ClientGrant con ScopeActions [read, share]
  Entonces se rechaza con forbidden_scope_action y no se guarda nada

Escenario: dos concesiones vigentes para el mismo par
  Dado una concesión vigente de "ana" con "cli-ia"
  Cuando se intenta insertar otra vigente para el mismo par
  Entonces el repositorio la rechaza por el índice único

Escenario: deshabilitar el cliente o desactivar al usuario
  Dado concesiones de "ana" y de "luis" con "cli-ia"
  Cuando el superadmin deshabilita "cli-ia"
  Entonces las dos concesiones quedan revocadas con reason client_disabled y se publica OAuthClientDisabled

Escenario: Token de IA con aprobación fuera de banda por defecto
  Dado "ana" con Sesión Pwa
  Cuando emite un Token de tipo ai sin indicar requireOutOfBandApproval
  Entonces el Token tiene RequireOutOfBandApproval true y el CurrentPrincipal de ese Token lo lleva

Escenario: desactivar la opción
  Dado ese Token
  Cuando "ana" envía PATCH /api/tokens/{id} con requireOutOfBandApproval false
  Entonces responde 204, se audita identity.token.updated y la siguiente petición del Token lleva RequireOutOfBandApproval false

Escenario: cambiar la opción de un Token ajeno
  Dado un Token de "luis"
  Cuando "ana" envía PATCH /api/tokens/{id}
  Entonces responde 404 token_not_found y se audita identity.access.denied

Escenario: migración de las Sesiones de E1
  Dado una Sesión OAuthClient de "cli-ia" creada en E1 sin concesión
  Cuando se aplica la migración de E8
  Entonces la Sesión queda revocada, su refresh token falla con invalid_grant y hay una entrada identity.session.revoked con reason grant_migration

Escenario: principal actual de una credencial de IA
  Dado un Token de tipo ai vigente de "ana" y otro de tipo api_key
  Cuando Approvals pide GetAiCredentialPrincipalAsync de cada uno y de una concesión revocada
  Entonces devuelve el principal del Token ai y null para el api_key y para la concesión revocada
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Reglas de `ClientGrant` (tabla con todas las acciones del catálogo, vacíos, límite de Nodos) |
| Aplicación | `ValidateSessionAsync` con concesión vigente, cambiada, revocada y ausente; `GetAiCredentialPrincipalAsync` (Token `Ai`, `ApiKey`, caducado, revocado, dueño desactivado, concesión) |
| Integración | Repositorio e índice único con PostgreSQL; revocación en cascada con OpenIddict; ningún log contiene el alcance completo |
| Arquitectura | `Identity.Domain` sin EF Core ni OpenIddict |

## Notas de diseño
- La concesión no tiene caducidad propia: la limita la Sesión deslizante (`PwaRefreshLifetime`) **(decisión local)**.
- El alcance se lee de BD en cada petición (cacheado por petición), como el estado del usuario (§6.5).
- Cambio de E8 sobre 0078: el filtro lo aplica 0262.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
