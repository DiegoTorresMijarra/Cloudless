---
id: 0265
titulo: Autenticar las llamadas a /mcp con Tokens de IA y tokens de audiencia MCP, y publicar los metadatos de recurso protegido
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0035, ADR-0009, ADR-0025, ADR-0018]
depende_de: [0030, 0261, 0262, 0264]
estado: pendiente
---

## Contexto
`/mcp` acepta solo Tokens `dc_ai_…` y access tokens de Sesiones `OAuthClient` emitidos para el recurso MCP; nunca tokens de la PWA, de Dispositivos ni de otra audiencia (*confused deputy*), y publica los metadatos de RFC 9728. Ver [mcp.md §3](../../docs/modules/mcp.md#3-autenticación-y-autorización-oauth-para-mcp). **A revisar con S2**: cómo sirve el SDK los metadatos por petición.

## Alcance
- Política `McpCredential` y esquema de autenticación de `/mcp` (con `AddMcp` del SDK o un manejador propio) que reutiliza el *policy scheme* del Host: `dc_ai_` → `ValidateToken` (tipo `Ai`); JWT → validación de OpenIddict con audiencias = recursos MCP y `dc_kind = oauth_client`.
- `dc_ak_…`, JWT de Sesiones `Pwa` o `Device`, JWT sin la audiencia MCP o sin concesión → `401`.
- `401` con `WWW-Authenticate: Bearer realm="mcp", scope="dc.mcp", resource_metadata="…"` y `error="invalid_token"` si había credencial (N11).
- `GET /.well-known/oauth-protected-resource/mcp` con `resource` de la `PublicUrl` de la petición; **sin** alias en la raíz (N11).
- Auditoría `mcp.access.denied` (agregada) con `reason`.
- Nota en la guía de despliegue: Caddy reenvía `/mcp` y los metadatos.

## Fuera de alcance
- Emisión de los tokens (0261). Límites (0266).

## Criterios de aceptación
```gherkin
Escenario: Token de IA
  Dado un Token dc_ai_ vigente de "ana"
  Cuando llama a tools/list en /mcp
  Entonces responde 200 y el principal es de tipo Token con su Scope

Escenario: Sesión OAuthClient con audiencia MCP
  Dado un access token de "cli-ia" con aud "https://nube.casa/mcp" y concesión vigente
  Cuando llama a /mcp
  Entonces responde 200 con SessionKind OAuthClient y el Scope de la concesión

Escenario: sin credencial
  Cuando se llama a /mcp sin Authorization
  Entonces responde 401 con WWW-Authenticate que incluye scope="dc.mcp" y resource_metadata="https://nube.casa/.well-known/oauth-protected-resource/mcp"

Escenario: sin alias en la raíz
  Cuando se pide GET /.well-known/oauth-protected-resource
  Entonces responde 404

Escenario: API key
  Dado un Token dc_ak_ vigente
  Cuando llama a /mcp
  Entonces responde 401 con error="invalid_token" y se audita mcp.access.denied con reason token_kind_not_allowed

Escenario: token de la PWA del superadmin
  Dado un access token de una Sesión Pwa del superadmin
  Cuando llama a /mcp
  Entonces responde 401 y se audita mcp.access.denied con reason wrong_audience

Escenario: token de otro recurso
  Dado un access token de "cli-ia" con scope dc.api (sin audiencia MCP)
  Cuando llama a /mcp
  Entonces responde 401 con reason wrong_audience

Escenario: concesión revocada
  Dado un access token MCP válido cuya concesión se acaba de revocar
  Cuando llama a /mcp
  Entonces responde 401 con reason no_grant

Escenario: metadatos de recurso protegido
  Cuando se pide GET /.well-known/oauth-protected-resource/mcp por https://nube.casa
  Entonces responde resource "https://nube.casa/mcp", authorization_servers ["https://nube.casa"] y scopes_supported ["dc.mcp", "offline_access"]

Escenario: interruptor apagado
  Dado Mcp:Enabled false
  Cuando se piden los metadatos
  Entonces responde 404
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Cada credencial de mcp.md §3.1 contra `/mcp` con OpenIddict y PostgreSQL; metadatos con dos `PublicUrls`; auditoría agregada |
| Contrato | El cliente del SDK descubre el servidor de autorización desde el `401` (base de 0295) |

## Notas de diseño
- El principal de `/mcp` nunca tiene `SessionKind = Pwa`, así que no hay bases `Superadmin` ni `AdminAssignment` (ADR-0025).
- Credenciales solo en la cabecera `Authorization`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
