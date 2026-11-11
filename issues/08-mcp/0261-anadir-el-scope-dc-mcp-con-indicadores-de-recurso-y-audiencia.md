---
id: 0261
titulo: Añadir el scope dc.mcp con indicadores de recurso y la audiencia del recurso MCP
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0035, ADR-0008, ADR-0009]
depende_de: [0022, 0032, 0259]
estado: pendiente
---

## Contexto
La especificación MCP 2026-07-28 exige que los clientes envíen `resource` (RFC 8707) y que el servidor MCP solo acepte tokens emitidos para él; el *passthrough* de tokens está prohibido. Ver [identity.md §15.3](../../docs/modules/identity.md#153-scope-dcmcp-indicadores-de-recurso-y-audiencias) y [mcp.md §3.1](../../docs/modules/mcp.md#31-credenciales-admitidas). **A revisar con S2**: que los clientes reales envían `resource`.

## Alcance
- Scope `dc.mcp` registrado en OpenIddict y admitido en `allowedScopes` de los clientes de terceros (no en los de primera parte). Un cliente no puede tener `dc.mcp` y `dc.api` a la vez en `allowedScopes`: `RegisterOAuthClient` y `UpdateOAuthClient` (0032) responden `400 invalid_scope` (decisión del usuario U1, 2026-11-11).
- **Tokens de IA solo en `/mcp`** (decisión del usuario U1): el manejador de Tokens opacos de `DeviceCloud.Api` (*policy scheme* de identity.md §6.1) solo acepta `dc_ak_…`; un `dc_ai_…` en `/api/*` → `401 invalid_token`, `code = token_kind_not_allowed`, auditado `identity.access.denied` (agregado). Cambia el contrato de 0030 (nota de cambio en ese issue).
- Recursos MCP válidos: `{PublicUrl}/mcp` para cada `PublicUrls`. Con `dc.mcp`, `resource` obligatorio y válido en `/connect/authorize` y `/connect/token` (`invalid_target` si falta o no coincide); el access token lleva ese URI en `aud`. Un `resource` MCP sin `dc.mcp` → `invalid_target`. `dc.mcp` con `dc.api` → `invalid_scope`.
- El refresh conserva el recurso de la autorización original; otro recurso al refrescar → `invalid_target`.
- La validación de la API REST rechaza (`401`) los access tokens cuya `aud` contiene un recurso MCP.
- Metadatos del servidor de autorización con `dc.mcp` en `scopes_supported`.

## Fuera de alcance
- Validación en `/mcp` y metadatos de recurso protegido (0265).

## Criterios de aceptación
```gherkin
Escenario: token para el recurso MCP
  Dado el cliente "cli-ia" con dc.mcp permitido y PublicUrls ["https://nube.casa"]
  Cuando completa la autorización con scope "dc.mcp offline_access" y resource "https://nube.casa/mcp" en las dos peticiones
  Entonces el access token tiene aud ["https://nube.casa/mcp"] y dc_kind oauth_client

Escenario: sin resource
  Dado el mismo cliente
  Cuando pide /connect/authorize con scope dc.mcp y sin resource
  Entonces la respuesta OAuth es invalid_target y no se emite código

Escenario: resource de otro servidor
  Cuando pide resource "https://otro.example/mcp"
  Entonces la respuesta es invalid_target

Escenario: un cliente con los dos scopes
  Dado el superadmin
  Cuando registra o edita un cliente con allowedScopes [openid, dc.api, dc.mcp]
  Entonces responde 400 invalid_scope y el cliente no cambia

Escenario: los dos recursos a la vez
  Dado "cli-ia" con allowedScopes [openid, dc.mcp, offline_access]
  Cuando pide scope "dc.api dc.mcp"
  Entonces la respuesta es invalid_scope

Escenario: Token de IA en la API REST
  Dado un Token dc_ai_ vigente de "ana" con [read, delete] sobre "Casa"
  Cuando llama a GET /api/me o a DELETE /api/nodes/{id} de un Nodo de "Casa"
  Entonces responde 401 invalid_token con code token_kind_not_allowed, no se borra nada y se audita identity.access.denied

Escenario: API key en la API REST
  Dado un Token dc_ak_ vigente de "ana"
  Cuando llama a GET /api/me
  Entonces responde 200 como hasta ahora

Escenario: token MCP en la API REST
  Dado un access token con aud del recurso MCP
  Cuando se llama a GET /api/me
  Entonces responde 401

Escenario: refresh con otro recurso
  Dado un refresh token emitido para "https://nube.casa/mcp"
  Cuando se canjea con resource "https://nube.casa/api"
  Entonces la respuesta es invalid_target y el refresh no se consume

Escenario: cliente de primera parte
  Dado el cliente devicecloud-pwa
  Cuando pide scope dc.mcp
  Entonces la respuesta es invalid_scope

Escenario: varias URL públicas
  Dado PublicUrls ["https://nube.casa", "https://192.168.1.10:8443"]
  Cuando el cliente pide resource "https://192.168.1.10:8443/mcp"
  Entonces el token tiene esa audiencia
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Flujos de autorización, canje y refresh con OpenIddict y PostgreSQL para cada escenario; API REST con un token MCP |
| Contrato | La suite de `IIdentityProvider` (0034) añade los casos de `resource` |

## Notas de diseño
- OpenIddict valida el formato de `resource` y fija `aud` con `SetResources`; la regla «solo los URIs de `PublicUrls`» la decide `IIdentityGrantService` **(decisión local)**.
- La comparación de URIs es exacta tras normalizar esquema y *host* en minúsculas y quitar el puerto por defecto **(decisión local)**.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
