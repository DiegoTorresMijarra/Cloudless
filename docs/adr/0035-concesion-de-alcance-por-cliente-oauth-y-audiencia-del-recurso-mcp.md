# ADR-0035: Concesión de alcance por usuario y cliente OAuth, con audiencia del recurso MCP

- Estado: Aceptado
- Fecha: 2026-11-11
- Complementa a [ADR-0008](0008-identidad-puerto-openiddict.md) y a [ADR-0009](0009-servidor-mcp.md) (no los sustituye ni cambia su decisión); concreta el formato de los scopes que [ADR-0024](0024-tools-mcp-sensibles-solo-con-aprobacion-humana.md) dejó para E8

## Contexto y problema
Una IA llega al servidor MCP de dos formas: con un **Token de IA** opaco (`dc_ai_…`, con `ScopeNodeIds` y `ScopeActions`, [identity.md §6.7](../modules/identity.md#67-emisión-uso-y-revocación-de-tokens)) o con un **cliente OAuth de terceros** registrado a mano por el superadmin, que obtiene una Sesión `OAuthClient` por Authorization Code + PKCE ([identity.md §6.8](../modules/identity.md#68-registro-manual-de-clientes-oauth)). En E1 la Sesión `OAuthClient` actúa con todos los permisos de su usuario salvo las acciones sensibles (scope `dc.api`); no tiene restricción por Nodo.

[Q25](../research/04-handoff-especificador.md#preguntas-abiertas) dejó para E8 cómo se restringe por Nodos y acciones a un cliente MCP: scopes por acción con restricción por Nodo en el consentimiento, o exigir un Token opaco. El usuario lo decidió en la entrevista de E8 (2026-11-11): **el usuario elige en la pantalla de consentimiento las carpetas y las acciones que concede, como al emitir un Token de IA**; el acceso efectivo es la intersección con sus permisos, sin acciones sensibles.

Además, la especificación MCP 2026-07-28 exige que los clientes envíen el parámetro `resource` (RFC 8707) en la autorización y en el canje, y que el servidor MCP solo acepte tokens emitidos para él (prohíbe el *passthrough* de tokens); y describe el descubrimiento por los metadatos de recurso protegido (RFC 9728).

## Opciones consideradas
- **A.** Scopes OAuth con el Nodo dentro (`dc.read:<nodeId>`): el alcance viaja en el token, la PWA lo pide en el consentimiento.
- **B. Concesión persistente por usuario y cliente**: el consentimiento guarda en Identity un registro con `ScopeNodeIds` y `ScopeActions`; los scopes OAuth siguen siendo pocos y estándar (`dc.mcp`, `offline_access`) y el alcance se lee de la base de datos en cada petición.
- **C.** No admitir OAuth para MCP: solo Tokens de IA.

## Decisión
**Opción B.**
- **Concesión de cliente** (`ClientGrant`): `(UserId, ClientId, ScopeNodeIds[], ScopeActions[], CreatedAt, UpdatedAt, RevokedAt?, Version)`, como mucho una vigente por usuario y cliente. Se crea o se cambia en el consentimiento; el usuario elige carpetas (Nodos) y acciones con las mismas reglas que al emitir un Token de IA: cada Nodo existe, está activo y el usuario tiene `token.issue` sobre él (como [Q24](../research/04-handoff-especificador.md#preguntas-abiertas)); las acciones son del catálogo de ADR-0007 y nunca `share`, `admin` ni `token.issue`.
- **Toda Sesión `OAuthClient` de un cliente de terceros va ligada a una concesión** (claim `dc_grant`). En cada petición, `ValidateSessionAsync` comprueba que la concesión sigue vigente y entrega su alcance en `CurrentPrincipal.Scope`, como el de un Token. Authorization aplica a esas Sesiones el mismo filtro que a los Tokens (acción en `ScopeActions` y Nodo en el subárbol de algún `ScopeNodeIds`) antes de evaluarlas como su usuario. Una Sesión `OAuthClient` sin concesión vigente no alcanza ningún Nodo. Cambiar el alcance tiene efecto en la petición siguiente; revocar la concesión revoca las Sesiones de ese usuario con ese cliente.
- **Scopes OAuth**: se añade `dc.mcp` (acceso al recurso MCP). `dc.api` no cambia. Un mismo token no se pide para los dos recursos: pedir `dc.mcp` y `dc.api` a la vez es `invalid_scope`.
- **Audiencia**: el recurso MCP es `{PublicUrl}/mcp` para cada URL de `PublicUrls`. Una petición de autorización o de token con `dc.mcp` exige `resource` igual a uno de esos URIs (`invalid_target` si no); el access token lleva ese URI en `aud`. `/mcp` solo acepta access tokens con esa audiencia, de una Sesión `OAuthClient`, y Tokens opacos de tipo `Ai`. La API REST rechaza los access tokens con audiencia MCP. Así un token de la PWA, de un Dispositivo o de otro recurso no sirve en `/mcp`, y uno de MCP no sirve en la API REST.
- **Descubrimiento**: el servidor publica los metadatos de recurso protegido de `/mcp` (RFC 9728) con el emisor de OpenIddict como servidor de autorización y `scopes_supported` = `dc.mcp` y `offline_access`, y responde `401` con `WWW-Authenticate: Bearer resource_metadata="…"`.
- **Consentimiento**: muestra el nombre del cliente escapado y truncado, su `client_id`, el dominio de su `redirect_uri` y quién lo registró y cuándo, y el alcance elegido en lenguaje claro, recordando que el cliente nunca compartirá, administrará, emitirá Tokens ni gestionará usuarios sin una aprobación aparte. Se recuerda mientras la concesión siga vigente y el cliente no pida más.
- **A revisar con S2** (spikes [0003](../../issues/00-spikes/0003-prototipar-servidor-mcp-minimo-con-oauth-openiddict.md) y [0004](../../issues/00-spikes/0004-probar-tool-destructiva-con-mrtr-y-aprobacion-fuera-de-banda.md)): el mecanismo de registro de clientes sin DCR (ya condicionado en Q16) y que los clientes MCP reales envían `resource` y completan el consentimiento. Si S2 lo desmiente, se registra en un ADR nuevo.

## Consecuencias
- Positivas:
  - Un cliente OAuth de IA y un Token de IA tienen el mismo modelo de alcance, el mismo filtro en Authorization y las mismas reglas de emisión: una sola tabla de verdad.
  - El alcance se puede reducir o revocar desde la PWA con efecto inmediato, sin esperar a que caduque un token.
  - La audiencia cierra el *confused deputy*: un token robado o reenviado desde otro recurso no sirve en `/mcp`, ni uno de `/mcp` en la API.
- Negativas:
  - Una consulta más por petición para leer la concesión (cacheable por petición).
  - Cambia lo especificado en E1 para los clientes de terceros: el consentimiento de [0032](../../issues/01-identidad/0032-registrar-manualmente-clientes-oauth.md) y [0038](../../issues/01-identidad/0038-crear-las-pantallas-de-clientes-oauth-y-consentimiento.md) pasa a pedir el alcance, también para `dc.api` ([Q115](../research/04-handoff-especificador.md#preguntas-abiertas)).
  - El alcance no viaja en el token: un servidor de recursos externo no podría aplicarlo. No hay ninguno en el MVP.
- Implementación: [identity.md §15](../modules/identity.md#15-ampliaciones-de-e8), [authorization.md §16](../modules/authorization.md#16-ampliaciones-de-e8), [mcp.md §3](../modules/mcp.md#3-autenticación-y-autorización-oauth-para-mcp) e issues 0259–0263, 0265, 0293 y 0294.
