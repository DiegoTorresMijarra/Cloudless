---
id: 0308
titulo: Registrar clientes OAuth confidenciales con secreto mostrado una vez y autenticarlos con PKCE
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0035, ADR-0018]
depende_de: [0011, 0032, 0261]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q118](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11): el superadmin puede registrar clientes OAuth **confidenciales** (p. ej. el conector remoto de claude.ai, que pide `client_id` y secreto a mano). El servidor genera el secreto, lo muestra una vez y lo guarda solo como hash; `client_secret_basic` o `client_secret_post`, y PKCE sigue siendo obligatorio. Cambia la decisión local de E1 «sin clientes confidenciales» ([0032](../01-identidad/0032-registrar-manualmente-clientes-oauth.md)). Ver [identity.md §15.9](../../docs/modules/identity.md#159-clientes-oauth-confidenciales-q118).

## Alcance
- `clientType` (`public` por defecto \| `confidential`) en `RegisterOAuthClient` y `POST /api/admin/oauth-clients`; con `confidential`, secreto `dc_cs_…` de 256 bits en `201 {clientId, clientSecret}` con `no-store`.
- Aplicación de OpenIddict con `ClientType = confidential` y `ClientSecret` (OpenIddict guarda el hash PBKDF2 y compara en tiempo constante); `Requirements.Features.ProofKeyForCodeExchange` en todos los clientes de terceros.
- Autenticación del cliente en `/connect/token` y `/connect/revoke` con `client_secret_basic` o `client_secret_post`; `token_endpoint_auth_methods_supported` en los metadatos; `401 invalid_client` auditado `identity.oauth_client.authentication_failed` (agregado).
- Solo los *grants* `authorization_code` y `refresh_token`, con consentimiento con alcance y concesión como los públicos (§15.2); cualquier otro *grant*, como `client_credentials`, `400 unauthorized_client` (revisión del PR #19, N4).
- `redirect_uri` solo `https` para los confidenciales, al registrar **y en `PATCH redirectUris`** (N5); `clientType` inmutable (`400 client_type_immutable`).
- `clientType` y `secretRotatedAt` (fecha del alta) en el listado.
- El prefijo `dc_cs_` en el componente de redacción por prefijo de 0011 (que ya lo incluye desde la auditoría de coherencia del 2026-11-24, I2).

## Fuera de alcance
- La pantalla (0309). La rotación del secreto ([0310](0310-rotar-el-secreto-de-los-clientes-oauth-confidenciales.md), sale de este issue en la revisión del PR #19, N11). `private_key_jwt` y `client_secret_jwt`. *Client ID Metadata Documents* (S2).

## Criterios de aceptación
```gherkin
Escenario: registrar un cliente confidencial
  Dado el superadmin en su Sesión Pwa
  Cuando registra "claude.ai" con clientType confidential, redirect https://claude.ai/api/mcp/auth_callback y scope dc.mcp
  Entonces responde 201 con clientId y clientSecret que empieza por dc_cs_, con Cache-Control no-store, y GET /api/admin/oauth-clients lo lista como confidential sin el secreto

Escenario: el secreto solo se guarda como hash
  Cuando se inspecciona la base de datos y los logs tras el alta
  Entonces el secreto no aparece en claro en ninguna tabla, log ni entrada de auditoría

Escenario: autorización completa con secreto y PKCE
  Dado ese cliente y un usuario que consiente con alcance
  Cuando el cliente canjea el código en /connect/token con client_secret_basic (o client_secret_post), code_verifier y resource
  Entonces recibe tokens de una Sesión OAuthClient con la audiencia MCP

Escenario: sin secreto, secreto erróneo o sin PKCE
  Cuando canjea el código sin secreto, con un secreto incorrecto o sin code_verifier
  Entonces responde 401 invalid_client (los dos primeros) o 400 invalid_grant / invalid_request (sin PKCE) y se audita el fallo

Escenario: permiso denegado: un admin registra un confidencial
  Dado un usuario con rol admin en su Sesión Pwa
  Cuando llama a POST /api/admin/oauth-clients con clientType confidential
  Entonces responde 403 y se audita identity.access.denied

Escenario: permiso denegado: credenciales que no son una Sesión Pwa
  Dado una API key del superadmin, o una Sesión OAuthClient del superadmin con dc.api
  Cuando llama a POST /api/admin/oauth-clients con clientType confidential
  Entonces responde 403 interactive_session_required y se audita identity.access.denied

Escenario: un Token de IA en la API REST
  Dado un Token de IA (dc_ai_) del superadmin
  Cuando llama a POST /api/admin/oauth-clients
  Entonces responde 401 invalid_token con code token_kind_not_allowed (U1)

Escenario: client_credentials no está permitido
  Dado el cliente confidencial con su secreto
  Cuando pide /connect/token con grant_type client_credentials y client_secret_basic
  Entonces responde 400 unauthorized_client y no se emite ningún token

Escenario: un confidencial pasa por el consentimiento
  Dado el cliente confidencial y "ana" sin concesión con él
  Cuando el cliente inicia /connect/authorize con PKCE y resource
  Entonces "ana" llega a /consent, elige carpetas y acciones, y la Sesión OAuthClient resultante queda ligada a esa concesión

Escenario: loopback en un confidencial y cambio de tipo
  Cuando registra un confidencial con redirect http://127.0.0.1/cb, o envía clientType en un PATCH
  Entonces responde 400 invalid_redirect_uri (reason loopback_not_allowed_for_confidential) o 400 client_type_immutable

Escenario: loopback al editar un confidencial
  Dado el cliente confidencial registrado con https://claude.ai/api/mcp/auth_callback
  Cuando el superadmin envía PATCH con redirectUris ["http://localhost:8080/cb"]
  Entonces responde 400 invalid_redirect_uri con reason loopback_not_allowed_for_confidential y las redirectUris no cambian

Escenario: los clientes públicos no cambian
  Dado un cliente público registrado como en E1
  Cuando completa el flujo sin secreto con PKCE
  Entonces funciona igual que antes
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Alta y edición, validación de `redirectUris` por tipo y permisos con fakes |
| Contrato | La suite de `IIdentityProvider` (0034) gana los casos de cliente confidencial si 0034 ya existe |
| Integración | Flujo OAuth completo con OpenIddict y PostgreSQL: consentimiento, `client_secret_basic`, `client_secret_post`, secreto erróneo, `client_credentials`, logs sin secretos |

## Notas de diseño
- `https` obligatorio: decisión local, justificada en identity.md §15.9.
- Depende de 0011 para la limpieza de secretos de los logs (revisión del PR #19, N6, decisión del agente: ver 0303); 0039 no hace falta.
- **A revisar con S2** (0003, 0299): que el conector de claude.ai complete el flujo con este cliente.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
