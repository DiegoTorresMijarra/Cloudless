# ADR-0008: Identidad detrás de un puerto; OpenIddict embebido; tokens con scopes

- Estado: Aceptado (2026-11-24, decisión del usuario, auditoría de coherencia 2026-11-24)
- Fecha: 2026-11-04

## Contexto y problema
Hay tres tipos de principal (usuario, dispositivo, token/IA). El servidor MCP actúa como resource server OAuth. Se quiere un IdP embebido por defecto y la posibilidad de usar uno externo.

## Opciones consideradas
- **OpenIddict** embebido.
- Keycloak.
- Authentik.

## Decisión
- Puerto `IIdentityProvider` + validación estándar JWT/OIDC en ASP.NET Core.
- **Adaptador por defecto: OpenIddict** (versión 7.x con soporte .NET 10; mantenerse en la última versión parcheada).
- Flujos:
  - PWA: Authorization Code + PKCE.
  - Dispositivos: credencial de dispositivo emitida al registrar (código de vinculación mostrado en la PWA), con refresh tokens rotatorios y revocables.
  - API keys / tokens de IA: emitidos desde la PWA con scopes (nodos + acciones) y caducidad.
  - Clientes MCP: OAuth según la especificación MCP 2026-07-28, que depreca el Dynamic Client Registration; validar en el spike de MCP el mecanismo de registro de clientes a soportar.
- Keycloak/Authentik como adaptador futuro mediante OIDC estándar.

## Consecuencias
- Positivas: sin contenedores extra; control total del modelo de tokens.
- Negativas: hay que construir las pantallas de login y consentimiento y seguir los avisos de seguridad de OpenIddict.
