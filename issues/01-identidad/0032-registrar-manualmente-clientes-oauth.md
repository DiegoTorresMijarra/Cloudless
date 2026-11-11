---
id: 0032
titulo: Registrar manualmente clientes OAuth de terceros con consentimiento
epica: E1 Identidad
tipo: feature
tamaño: M
adrs: [ADR-0008, ADR-0009, ADR-0018]
depende_de: [0024, 0026, 0003, 0004]
estado: pendiente
---

## Contexto
Decisión del usuario: registro manual de clientes OAuth (clientes MCP) desde la PWA ya en E1, **solo por el `superadmin`** (no por los `admin`) y sin Dynamic Client Registration ([Q16](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta). ADR-0008 deja la validación del mecanismo al spike S2.

**Riesgo y dependencia de revisión**: el spike S2 (issues [0003](../00-spikes/0003-prototipar-servidor-mcp-minimo-con-oauth-openiddict.md) y [0004](../00-spikes/0004-probar-tool-destructiva-con-mrtr-y-aprobacion-fuera-de-banda.md)) puede concluir que los clientes MCP reales necesitan otro mecanismo (p. ej. Client ID Metadata Documents). Decisión del usuario (Q16): este issue **se revisa con la conclusión de S2 antes de implementarse**; si cambia el mecanismo, el issue se reescribe antes de empezarlo. Ver [identity.md §6.8](../../docs/modules/identity.md#68-registro-manual-de-clientes-oauth).

## Alcance
- Casos de uso `RegisterOAuthClient`, `UpdateOAuthClient`, `DisableOAuthClient`, `ListOAuthClients` (solo `superadmin`) y su implementación en `IIdentityProvider`.
- Endpoints `/api/admin/oauth-clients` (§10.7).
- Cliente público, sin secreto, PKCE `S256` obligatorio, solo `authorization_code` + `refresh_token`, consentimiento obligatorio.
- `redirectUris`: HTTPS, o `http://127.0.0.1` / `http://localhost` con cualquier puerto (clientes nativos, RFC 8252); sin comodines ni fragmentos.
- Scopes permitidos: subconjunto de `openid`, `profile`, `offline_access`, `dc.api`. `dc.api` **excluye las acciones sensibles** (`share`, `admin`, `token.issue`) y la gestión de identidad: un cliente OAuth tiene el mismo límite que un Token de IA ([Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)). Ningún scope permite pedirlas.
- Consentimiento: `/connect/authorize` redirige a `/consent` de la PWA cuando el cliente lo exige; `POST /api/auth/consent` (cookie + antiforgery) aprueba o deniega; la aprobación se recuerda por usuario y cliente.
- Deshabilitar revoca todas las Sesiones del cliente. Los clientes de primera parte no se pueden modificar.
- Auditoría `identity.oauth_client.registered`, `.updated`, `.disabled`.

## Fuera de alcance
- Formato de los scopes de Nodos y acciones para clientes MCP ([Q25](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): se decide en E8 con el resultado de S2), tools MCP y flujo de aprobación humana para las acciones sensibles (Approvals, E8). Pantallas (0038).

## Criterios de aceptación
```gherkin
Escenario: registrar un cliente y autorizarlo
  Dado el superadmin registra "Claude Desktop" con redirect http://127.0.0.1/callback y scopes openid y dc.api
  Cuando un usuario completa /connect/authorize con PKCE desde ese cliente y aprueba el consentimiento
  Entonces el cliente recibe un código canjeable por tokens de una Sesión OAuthClient

Escenario: un cliente OAuth no ejerce acciones sensibles ni gestiona identidad
  Dado una Sesión OAuthClient de "diego" (superadmin) con el scope dc.api
  Cuando el cliente llama a POST /api/admin/users o a PUT /api/admin/users/{id}/role
  Entonces responde 403 interactive_session_required y se audita identity.access.denied

Escenario: el usuario deniega el consentimiento
  Dado una solicitud de autorización de un cliente de terceros
  Cuando el usuario deniega
  Entonces el cliente recibe access_denied y no se crea Sesión

Escenario: redirect_uri no permitida
  Dado el superadmin
  Cuando registra un cliente con redirect "http://ejemplo.com/cb" o "https://*.ejemplo.com/cb"
  Entonces responde 400 invalid_redirect_uri

Escenario: un admin intenta registrar un cliente
  Dado un usuario con rol admin
  Cuando llama a POST /api/admin/oauth-clients
  Entonces responde 403 y se audita identity.access.denied

Escenario: deshabilitar un cliente
  Dado un cliente con Sesiones activas
  Cuando el superadmin lo deshabilita
  Entonces sus refresh tokens fallan con invalid_grant, sus access tokens reciben 401 y no puede iniciar nuevas autorizaciones

Escenario: modificar un cliente de primera parte
  Dado el cliente devicecloud-pwa
  Cuando el superadmin intenta modificarlo o deshabilitarlo
  Entonces responde 409 client_is_first_party
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Validación de `redirectUris` y scopes (tabla de casos), permisos y auditoría |
| Integración | Registro, autorización con consentimiento, denegación y deshabilitado con PostgreSQL |
| Manual | Si S2 ya cerró: un cliente MCP real completa el flujo (tabla en `docs/research/06-spike-s2-mcp.md`) |

## Notas de diseño
- Solo el `superadmin` registra clientes porque son configuración global (requisito 11); confirmado por el usuario en Q16.
- No hay clientes confidenciales en E1 (decisión local). **Cambio de Q118** (decisión del usuario del 2026-11-11, [Q118](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) resuelta): esta decisión local deja de valer; el superadmin puede registrar también clientes **confidenciales**, con secreto generado por el servidor, mostrado una vez y guardado solo como hash, `client_secret_basic` o `client_secret_post`, PKCE igualmente obligatorio y rotación del secreto sin solape. Lo implementan [0308](../08-mcp/0308-registrar-clientes-oauth-confidenciales-con-secreto-mostrado-una-vez.md) (alta y autenticación) y [0310](../08-mcp/0310-rotar-el-secreto-de-los-clientes-oauth-confidenciales.md) (rotación sin solape, decidida por el usuario, D3) sobre este issue, sin cambiar sus escenarios (los clientes que registra siguen siendo públicos por defecto); ver [identity.md §15.9](../../docs/modules/identity.md#159-clientes-oauth-confidenciales-q118).
- **Cambio de E8** (2026-11-11, decisión del usuario sobre Q25, [ADR-0035](../../docs/adr/0035-concesion-de-alcance-por-cliente-oauth-y-audiencia-del-recurso-mcp.md)): el consentimiento de un cliente de terceros pide además las carpetas y acciones que se conceden y crea una **concesión de cliente** ligada a la Sesión (también con `dc.api`, [Q115](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); y `dc.mcp` se añade a los scopes permitidos. Lo implementan [0259](../08-mcp/0259-modelar-la-concesion-de-cliente-y-cargar-su-alcance-en-la-sesion.md), [0260](../08-mcp/0260-pedir-el-alcance-en-el-consentimiento-de-los-clientes-de-terceros.md) y [0261](../08-mcp/0261-anadir-el-scope-dc-mcp-con-indicadores-de-recurso-y-audiencia.md); los escenarios de este issue no cambian, salvo que «aprueba el consentimiento» incluye elegir al menos una carpeta y una acción ([identity.md §15](../../docs/modules/identity.md#15-ampliaciones-de-e8)). La concesión también con `dc.api` es decisión del usuario (U6, 2026-11-11, revisión del PR #18; resuelve Q115).
- **Cambio de E8, revisión del PR #18** (decisión del usuario U1, 2026-11-11): un cliente no puede tener `dc.api` y `dc.mcp` a la vez en `allowedScopes` (`400 invalid_scope` al registrarlo o editarlo; lo implementa 0261).
- **Para revisar con S2** (N12): las `redirect_uri` *loopback* tienen que aceptar cualquier puerto (RFC 8252 §7.3), como ya dice el alcance; el conector de claude.ai pide `client_id` y **secreto** a mano con el *callback* `https://claude.ai/api/mcp/auth_callback` y el perfil Internet, mientras que este issue solo crea clientes públicos ([Q118](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta: los confidenciales llegan con 0308); y los Client ID Metadata Documents son una alternativa a valorar.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
