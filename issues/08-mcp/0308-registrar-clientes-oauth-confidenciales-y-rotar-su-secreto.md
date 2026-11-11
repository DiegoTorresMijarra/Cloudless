---
id: 0308
titulo: Registrar clientes OAuth confidenciales con secreto mostrado una vez y rotar su secreto
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0035, ADR-0018]
depende_de: [0032, 0261]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q118](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11): el superadmin puede registrar clientes OAuth **confidenciales** (p. ej. el conector remoto de claude.ai, que pide `client_id` y secreto a mano). El servidor genera el secreto, lo muestra una vez y lo guarda solo como hash; `client_secret_basic` o `client_secret_post`, y PKCE sigue siendo obligatorio. Cambia la decisión local de E1 «sin clientes confidenciales» ([0032](../01-identidad/0032-registrar-manualmente-clientes-oauth.md)). Ver [identity.md §15.9](../../docs/modules/identity.md#159-clientes-oauth-confidenciales-q118).

## Alcance
- `clientType` (`public` por defecto \| `confidential`) en `RegisterOAuthClient` y `POST /api/admin/oauth-clients`; con `confidential`, secreto `dc_cs_…` de 256 bits en `201 {clientId, clientSecret}` con `no-store`.
- Aplicación de OpenIddict con `ClientType = confidential` y `ClientSecret` (OpenIddict guarda el hash PBKDF2 y compara en tiempo constante); `Requirements.Features.ProofKeyForCodeExchange` en todos los clientes de terceros.
- Autenticación del cliente en `/connect/token` y `/connect/revoke` con `client_secret_basic` o `client_secret_post`; `token_endpoint_auth_methods_supported` en los metadatos; `401 invalid_client` auditado `identity.oauth_client.authentication_failed` (agregado).
- `redirect_uri` solo `https` para los confidenciales; `clientType` inmutable (`400 client_type_immutable`).
- Rotación `POST /api/admin/oauth-clients/{clientId}/secret` sin solape: sustituye el hash, revoca las Sesiones del cliente, conserva las concesiones; `identity.oauth_client.secret_rotated`.
- `clientType` y `secretRotatedAt` en el listado.
- El prefijo `dc_cs_` en la limpieza de logs de 0011/0039.

## Fuera de alcance
- La pantalla (0309). `private_key_jwt` y `client_secret_jwt`. *Client ID Metadata Documents* (S2).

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

Escenario: permiso denegado: un admin registra o rota
  Dado un usuario con rol admin, o un Token del superadmin
  Cuando llama a POST /api/admin/oauth-clients con confidential o a …/secret
  Entonces responde 403 y se audita identity.access.denied

Escenario: rotar el secreto
  Dado el cliente confidencial con Sesiones activas
  Cuando el superadmin rota el secreto
  Entonces responde 200 con un secreto nuevo, el anterior deja de valer al instante (invalid_client), las Sesiones del cliente quedan revocadas, las concesiones siguen y se audita identity.oauth_client.secret_rotated

Escenario: rotar un cliente que no es confidencial
  Cuando el superadmin rota el secreto de un cliente público, de devicecloud-pwa o de un cliente deshabilitado
  Entonces responde 409 client_not_confidential, 409 client_is_first_party o 409 client_disabled

Escenario: loopback en un confidencial y cambio de tipo
  Cuando registra un confidencial con redirect http://127.0.0.1/cb, o envía clientType en un PATCH
  Entonces responde 400 invalid_redirect_uri (reason loopback_not_allowed_for_confidential) o 400 client_type_immutable

Escenario: los clientes públicos no cambian
  Dado un cliente público registrado como en E1
  Cuando completa el flujo sin secreto con PKCE
  Entonces funciona igual que antes
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Alta, validación de `redirectUris` por tipo, rotación y permisos con fakes |
| Contrato | La suite de `IIdentityProvider` (0034) gana los casos de cliente confidencial si 0034 ya existe |
| Integración | Flujo OAuth completo con OpenIddict y PostgreSQL: `client_secret_basic`, `client_secret_post`, secreto erróneo, rotación con Sesiones vivas, logs sin secretos |

## Notas de diseño
- Rotación sin solape y `https` obligatorio: decisiones del agente y locales, justificadas en identity.md §15.9.
- **A revisar con S2** (0003, 0299): que el conector de claude.ai complete el flujo con este cliente.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
