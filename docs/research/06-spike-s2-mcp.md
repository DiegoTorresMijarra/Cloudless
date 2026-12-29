# Spike S2 - Servidor MCP con OAuth de OpenIddict y registro de clientes sin DCR

- Issue: [0003](../../issues/00-spikes/0003-prototipar-servidor-mcp-minimo-con-oauth-openiddict.md). El [0004](../../issues/00-spikes/0004-probar-tool-destructiva-con-mrtr-y-aprobacion-fuera-de-banda.md) (MRTR, destructivas y aprobación) está pendiente.
- Código y cómo ejecutarlo: [`spikes/s2-mcp/`](../../spikes/s2-mcp/README.md).
- Fecha: 2026-12-29.

**Las conclusiones son provisionales**: todo lo comprobado usa el cliente del SDK de C# o peticiones HTTP escritas en los tests, contra un servidor en memoria. No se ha probado ningún cliente real (§7).

## 1. Versiones

| Componente | Versión |
|---|---|
| .NET SDK | 10.0.405 |
| `ModelContextProtocol.AspNetCore` | 2.5.0 |
| `ModelContextProtocol.Extensions.Tasks` | 2.5.0 |
| `OpenIddict.AspNetCore`, `OpenIddict.EntityFrameworkCore` | 7.9.0 |
| `Microsoft.EntityFrameworkCore.Sqlite` (solo spike) | 10.0.15 |
| Revisión del protocolo negociada | 2026-07-28 |

El spike fija además `System.Security.Cryptography.ProtectedData` 10.0.15 y `Microsoft.Bcl.Cryptography` 10.0.16 como versiones transitivas: la restauración resolvía `Microsoft.Bcl.Cryptography` 10.0.2, con el aviso de vulnerabilidad NU1903. Habrá que revisarlo al añadir OpenIddict o el SDK al CPM de producción.

Las API de tareas, resultados alternativos y métodos propios del SDK son experimentales (`MCPEXP001`, `MCPEXP002`): pueden cambiar entre versiones.

## 2. Flujo observado

Comprobado con tests (47 en verde), salvo lo marcado como «observado», que se vio al explorar y no tiene aserción.

1. `POST /mcp` sin token: `401` con `WWW-Authenticate: Bearer resource_metadata="{PublicUrl}/.well-known/oauth-protected-resource/mcp"`.
2. Metadatos del recurso y del servidor de autorización.
3. `GET /connect/authorize` con `scope=dc.mcp offline_access`, `resource={PublicUrl}/mcp` y PKCE S256; consentimiento; código.
4. `POST /connect/token` con `resource`; token de acceso con `aud = {PublicUrl}/mcp` y token de refresco, que conserva la audiencia al renovar.
5. `server/discover`, `tools/list` y `tools/call list_children`.

El cliente del SDK hace los pasos 1 a 5 solo, con un `client_id` preconfigurado y un *callback* de *loopback*: envía `resource`, `S256` y los scopes `dc.mcp offline_access`.

Observado: `GET /mcp` responde `405`; `server/discover` anuncia `supportedVersions: ["2026-07-28"]` y las capacidades `tools` y `extensions["io.modelcontextprotocol/tasks"]`, y usa como nombre de servidor el del ensamblado.

## 3. Errores y rechazos

| Caso | Respuesta | Evidencia |
|---|---|---|
| Sin token, token inválido o de otra audiencia | `401`, solo con `resource_metadata` (sin `realm`, `scope` ni `error`) | estado y `resource_metadata` comprobados; ausencia del resto, observada |
| Token sin `dc.mcp` | `403`, `Bearer error="insufficient_access"` (no `insufficient_scope`), sin `resource_metadata` ni `scope`; aviso en el log | estado y log comprobados; cabecera observada |
| `dc.mcp` sin `resource` en autorización o en el canje | `invalid_target` | comprobado |
| `resource` en el canje distinto del autorizado | `invalid_target`, **por código propio** | comprobado |
| Cliente confidencial sin secreto o con uno erróneo | rechazado (`basic` y `post`) | comprobado |
| `redirect_uri` no registrada | rechazada | comprobado |

Tropiezos que afectan a la implementación:

- **Emisor**: `authorization_servers` tiene que ser igual, carácter a carácter, al `issuer` de OpenIddict, que termina en `/`. Sin la barra, el cliente del SDK abandona (RFC 8414 §3.3).
- **Audiencia en el canje**: OpenIddict 7.9.0 aceptó un canje con `resource={PublicUrl}/other` tras autorizar `/mcp`. Hay que comparar en el endpoint de token con los recursos autorizados.
- **Audiencia por URL pública**: el rechazo de un token de otra audiencia es un *handler* propio de la validación de OpenIddict.
- **Metadatos de OpenIddict**: no anuncia `none` y sí `private_key_jwt`. Se añade `none` en el evento de configuración y `private_key_jwt` se quita en las opciones del servidor (quitarlo en el evento no surtió efecto).
- **Alias en la raíz**: el SDK responde también `/.well-known/oauth-protected-resource`; se suprime con `context.SkipHandler()`.

## 4. Registro de clientes sin DCR

El servidor no publica `registration_endpoint`. «Funciona» significa flujo completo hasta llamar a `/mcp` en los tests.

| Estrategia | Resultado | Pasos manuales | Límites |
|---|---|---|---|
| Público preregistrado (*callback* `https`) | Funciona | El superadmin registra nombre y *callback* y copia el `client_id` al cliente | El puerto y la ruta del *callback* son exactos |
| Confidencial, `client_secret_basic`, *callback* `https://claude.ai/api/mcp/auth_callback` | Funciona | Igual, y copiar el secreto, que se muestra una vez | Solo se ha simulado el conector |
| Confidencial, `client_secret_post`, mismo *callback* | Funciona | Igual | Igual |
| *Loopback* con puerto aleatorio | Funciona con `127.0.0.1` y `localhost` | Registrar la URI **sin puerto** y copiar el `client_id` | Ver abajo |
| *Client ID Metadata Documents* | Funciona con un prototipo propio y la descarga simulada | Ninguno en el servidor; el cliente usa como `client_id` la URL `https` de su documento | OpenIddict no lo trae; ver abajo |

El registro manual desde la PWA se simula con `POST /spike/clients`.

**Puerto de *loopback* (RFC 8252 §7.3).** OpenIddict 7.9.0 solo ignora el puerto si el cliente es `ApplicationType = native` y la URI registrada no lleva puerto. Comprobado: cualquier puerto en `127.0.0.1` y `localhost`; rechazados otra ruta, otra máquina, `https` y el cambio de puerto de un *callback* `https`. Observado: también `[::1]`; un cliente `web` rechaza el puerto distinto; un cliente nativo registrado con puerto solo admite ese; `127.0.0.1` y `localhost` no son intercambiables (se registran los dos).

**Client ID Metadata Documents.** OpenIddict 7.9.0 no tiene soporte: no se ha encontrado en la documentación de sus paquetes. El prototipo es un *handler* (unas 40 líneas) anterior a la validación del cliente, más la descarga protegida, que guarda el documento como cliente público. Riesgo de SSRF: el `client_id` es una URL que un anónimo hace descargar al servidor, desde la red doméstica.

- Mitigado en el prototipo: solo `https`, sin redirecciones ni *proxy*, dirección pública comprobada antes y al conectar, 16 KiB y 5 s. Los rechazos de direcciones internas y de `http` están probados. **La descarga correcta de la implementación real no está probada** (necesita un servidor HTTPS público).
- Sin resolver: cada `GET` y `POST` de autorización vuelve a descargar; peticiones anónimas crean filas de cliente; `client_name` lo controla quien publica el documento (por eso el consentimiento muestra además el `client_id` y la redirección); no se ha probado con un cliente real.

## 5. Tareas (Q114)

Comprobado:

- `CreateTaskResult` solo cuando la petición declara `io.modelcontextprotocol/tasks` en `_meta["io.modelcontextprotocol/clientCapabilities"].extensions` **y** la tool acaba en solicitud de aprobación; sin declaración, `approval_required` síncrono. Otra tool nunca devuelve tarea.
- `tasks/get` y `tasks/cancel` con *handlers* propios (`McpServerOptions.RequestHandlers`), en modo sin estado.
- Una tarea de otro cliente responde igual que una inexistente (`-32602`).
- `tasks/update`: `-32601`.
- Cancelar una tarea no cancelable: HTTP `200` con `{"code":-32602,"message":"The task cannot be cancelled.","data":{"code":"approval_not_pending"}}`.

**`CallToolWithAlternateHandler` no sirve junto a filtros.** Observado: con `Handlers.CallToolWithAlternateHandler` y `AddAuthorizationFilters`, la llamada da `500` con `InvalidOperationException`: «Cannot apply CallToolFilters when an explicit CallToolWithAlternateHandler is configured [...] Move the behavior to CallToolWithAlternateFilters». Se usa `options.Filters.Request.CallToolWithAlternateFilters`, que deja ejecutar la tool y sustituye su resultado.

Según el código, sin test: los *handlers* propios no comprueban que `tasks/*` declare la extensión y no pasan por los filtros de tools; la autorización del endpoint sí se aplica. La implementación real tiene que poner ahí límites y errores.

No prototipado: estados finales distintos de `cancelled`, `statusMessage` en `tasks/get`, `approvalUrl` en `_meta` y la persistencia (el almacén del spike está en memoria).

## 6. Puntos «a revisar con S2» de [mcp.md](../modules/mcp.md)

| Punto | Respuesta |
|---|---|
| §2.1 Versión del SDK | 2.5.0 |
| §2.1 Modo sin estado, `MapMcp("/mcp")`, `RequireAuthorization` | Confirmado con `HttpServerSessionMode.Stateless` |
| §2.1 Filtros | Los de autorización del SDK conviven con los filtros alternativos. El orden de varios `AddCallToolFilter` propios junto a ellos no se ha probado |
| §2.1 MRTR (`InputRequiredException`) | Pendiente (0004) |
| §3.3 Recurso por petición con `AddMcp` | **Sí**: `options.Events.OnResourceMetadataRequest`. No hace falta un endpoint propio. Hay que suprimir el alias en la raíz y añadir la `/` a `authorization_servers` |
| §3.5 Registro de clientes | El manual cubre los tres tipos (§4). *Client ID Metadata Documents* es viable pero no necesario |
| §3.5 Soporte real de MRTR | Pendiente (0004 y usuario) |
| §3.5 SDK: metadatos e `InputRequiredResult` | Metadatos, resuelto; `InputRequiredResult`, pendiente (0004) |
| §3.5 y §5.7 Tasks | API en §5. Comportamiento de clientes reales, pendiente (usuario) |
| §3.5 Envío de `resource` | El cliente del SDK lo envía. Clientes reales, pendiente (usuario). Ojo: el spike también lo exige al renovar el token |
| §3.5 Clientes reales | Pendiente (usuario), §7 |
| §5.7 Mecanismo | Cambia a `CallToolWithAlternateFilters` (§5) |
| §5.7 Forma del error de tarea no cancelable | La de §5 |
| §5.7 `working` frente a `input_required` | El spike usa `working`; qué avisa al humano en cada cliente, pendiente (usuario) |

## 7. Pendiente con clientes reales

| Comprobación | Claude Code | Claude Desktop | claude.ai |
|---|---|---|---|
| Completa el flujo con registro manual | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Tipo de cliente y método de autenticación que acepta | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| *Callback* que usa | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Envía `resource` al autorizar, canjear y renovar | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Usa *Client ID Metadata Documents* | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Declara la extensión Tasks y cómo muestra `working` | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |

## 8. Recomendación

1. Mantener SDK 2.5.0 en modo sin estado y OpenIddict 7.9.0: nada de lo probado lo impide.
2. Registro manual como única vía en E8 (público, confidencial y *loopback* sin puerto). *Client ID Metadata Documents*, solo si un cliente real lo exige, con decisión explícita y desactivado por defecto.
3. Tareas con `CallToolWithAlternateFilters`.
4. En producción, código propio para: las cabeceras `WWW-Authenticate` de [mcp.md §3.2](../modules/mcp.md) (ni el SDK ni OpenIddict las producen así con la configuración del spike), la comparación de `resource` en el endpoint de token, la audiencia por URL pública y los metadatos de §3.
5. Ejecutar la tabla de §7 antes de dar S2 por cerrado.
