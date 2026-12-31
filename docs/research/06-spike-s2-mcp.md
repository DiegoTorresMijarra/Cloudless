# Spike S2 - Servidor MCP con OAuth de OpenIddict y registro de clientes sin DCR

- Issue: [0003](../../issues/00-spikes/0003-prototipar-servidor-mcp-minimo-con-oauth-openiddict.md) y [0004](../../issues/00-spikes/0004-probar-tool-destructiva-con-mrtr-y-aprobacion-fuera-de-banda.md) (MRTR, destructivas y aprobación, §6).
- Código, cómo ejecutarlo y guía de la prueba manual: [`spikes/s2-mcp/`](../../spikes/s2-mcp/README.md).
- Fecha: 2026-12-29.

**Las conclusiones son provisionales**: todo lo comprobado usa el cliente del SDK de C# o peticiones HTTP escritas en los tests, contra un servidor en memoria. No se ha probado ningún cliente real (§8).

## 1. Versiones

| Componente | Versión |
|---|---|
| .NET SDK | 10.0.405 |
| `ModelContextProtocol.AspNetCore` | 2.4.1 |
| `ModelContextProtocol.Extensions.Tasks` | 2.4.1 |
| `OpenIddict.AspNetCore`, `OpenIddict.EntityFrameworkCore` | 7.9.0 |
| `Microsoft.EntityFrameworkCore.Sqlite` (solo spike) | 10.0.15 |
| Revisión del protocolo negociada | 2026-07-28 |

**Por qué 2.4.1 y no 2.5.0.** 2.5.0 arrastra `Microsoft.Extensions.*` 11.x a un servidor .NET 10 y obliga a quitar a mano un generador de código en el Host (visto en 0264; no comprobado en el spike). Con 2.4.1 el grafo del spike solo tiene `Microsoft.Extensions.*` 10.x. La suite de 0003 se repitió entera con 2.4.1 y sus resultados siguen valiendo, incluido lo de §5.

El spike fija además `Microsoft.Bcl.Cryptography` 10.0.16 como versión transitiva: sin ella, la restauración falla con NU1903 (10.0.2, a través de `Microsoft.IdentityModel.Tokens` 8.23.0, GHSA-jhxf-6qff-p2jg). Habrá que revisarlo al añadir OpenIddict o el SDK al CPM de producción.

Las API de tareas, resultados alternativos y métodos propios del SDK son experimentales (`MCPEXP001`, `MCPEXP002`): pueden cambiar entre versiones.

## 2. Flujo observado

Comprobado con tests (96 en verde), salvo lo marcado como «observado», que se vio al explorar y no tiene aserción.

1. `POST /mcp` sin token: `401` con `WWW-Authenticate: Bearer resource_metadata="{PublicUrl}/.well-known/oauth-protected-resource/mcp"`.
2. Metadatos del recurso y del servidor de autorización.
3. `GET /connect/authorize` con `scope=dc.mcp offline_access`, `resource={PublicUrl}/mcp` y PKCE S256; consentimiento; código.
4. `POST /connect/token` con `resource`; token de acceso con `aud = {PublicUrl}/mcp` y token de refresco. Al renovar, `resource` es opcional: si falta se conserva la audiencia concedida y si viene tiene que coincidir (`invalid_target` si no). La audiencia nunca se amplía.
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
| Renovación sin `resource` | se concede, con la misma audiencia | comprobado |
| Renovación con otro `resource` | `invalid_target` | comprobado |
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

## 6. Confirmación de operaciones destructivas (0004)

`delete_node` sobre datos falsos, con `destructiveHint` y la política `dc.delete`. Comprobado con el cliente del SDK y con peticiones HTTP, sin clientes reales.

### 6.1 MRTR

- El servidor lanza `InputRequiredException` con una elicitación de formulario `{confirm: boolean}` y el token en `requestState`; responde `resultType: input_required`. El cliente repite `tools/call` con los mismos argumentos, `inputResponses` y `requestState`, y el nodo se borra una sola vez.
- `decline`, `cancel` y `confirm = false`: no se borra nada (`cancelled_by_user`). Según el código, sin test, igual con la respuesta ausente o un `confirm` que no sea `true`.
- `OutOfBandApproval` forzado: un cliente con MRTR recibe `approval_required` (en el spike es un ajuste global, no una opción de la credencial).

### 6.2 Detección por petición

`McpServer.IsMrtrSupported` existe en 2.4.1, pero **no basta**: no dice que el cliente sepa mostrar la elicitación. El spike exige además la capacidad `elicitation` de **esa petición** (`context.JsonRpcRequest.Context?.ClientCapabilities`, con `context.Server.ClientCapabilities` de reserva) en modo formulario (o `elicitation: {}`).

| Cliente | Resultado |
|---|---|
| Protocolo 2026-07-28 y `elicitation` de formulario | `input_required` |
| Sin `elicitation`, o solo `url` | `approval_required` |
| Protocolo 2025-11-25 o 2025-06-18, aunque declare `elicitation` | `approval_required` (sin estado, `IsMrtrSupported` es `false`) |

### 6.3 Filtros

- `InputRequiredException` atraviesa `CallToolWithAlternateFilters`, `AddAuthorizationFilters` y dos `AddCallToolFilter` propios sin convertirse en error.
- Orden observado y fijado por test, con un resultado normal: `tasks>`, `audit>`, `client>`, `client<`, `audit<`, `tasks<` (el filtro alternativo envuelve a los de `AddCallToolFilter`, y estos se ejecutan en orden de registro).
- Con `InputRequiredException`: `tasks>`, `audit>`, `client>`, `client!`, `audit!`, `tasks!`. Los filtros ven pasar la **excepción**, no un resultado: un filtro de auditoría o de errores (0264, 0283) tiene que dejarla pasar y no registrarla como fallo.
- Una llamada que la autorización rechaza **no llega** a los filtros propios: lo que deba auditarse de un rechazo no puede ir en ellos.

### 6.4 Aprobación fuera de banda y token

- Sin MRTR: solicitud en memoria (15 min), respuesta `approval_required` con `approvalId`, `expiresAt`, `approvalUrl` y, **solo en el spike**, `confirmationToken`. El dueño decide en una página con la contraseña del spike; después la IA repite la llamada con el token y se borra.
- Token HMAC-SHA256 ligado a credencial, tool, hash de argumentos, capa, solicitud y caducidad, con nonce de un solo uso. Se rechazan, sin borrar: manipulado, de otra credencial, con otros argumentos, de la otra capa, caducado y ya usado. La comprobación de la tool está en el código, sin test (solo hay una tool destructiva).
- Dos canjes simultáneos del mismo token (forzados con un gancho que los detiene antes de consumir): solo uno borra, en las dos capas.
- Sin `dc.delete`: `delete_node` no aparece en `tools/list`, la llamada se rechaza y **no se crea solicitud**. El consentimiento permite no conceder ese permiso.
- Repetir sin aprobación devuelve la misma solicitud.

### 6.5 Nombres hostiles (mcp.md §5.5)

`DisplayText.Sanitize` quita controles y **todo** el formato Unicode (categoría Cf: bidi, anchura cero y demás), convierte saltos de línea y tabuladores en un espacio, recorta a 64 grafemas y, además, a 256 unidades UTF-16 (un grafema no tiene longitud máxima), y escapa `\`, `«` y `»`. Como mucho 20 objetivos con nombre. El saneado no impide que un nombre contenga instrucciones: llega al modelo por `list_children` tal cual, y la protección es la confirmación.

### 6.6 Contradicciones y huecos

- El Gherkin 2 del issue 0004 pide repetir la llamada **con un token de confirmación** tras aprobar. mcp.md §5.3 ejecuta la operación al aprobar, con el principal del dueño (ADR-0036), y la respuesta de §5.4 no lleva token. El spike hace lo del issue; producción debería seguir mcp.md.
- mcp.md §5.2 (paso 2) condiciona MRTR a `IsMrtrSupported`; falta la capacidad `elicitation` (§6.2).
- mcp.md §5.5 no menciona el resto de la categoría Cf (p. ej. U+061C), un tope para grafemas sin límite ni cómo escapar las comillas.

## 7. Puntos «a revisar con S2» de [mcp.md](../modules/mcp.md)

| Punto | Respuesta |
|---|---|
| §2.1 Versión del SDK | 2.4.1 (§1) |
| §2.1 Modo sin estado, `MapMcp("/mcp")`, `RequireAuthorization` | Confirmado con `HttpServerSessionMode.Stateless` |
| §2.1 Filtros | Conviven los de autorización, los alternativos y dos propios; orden en §6.3 |
| §2.1 MRTR (`InputRequiredException`) | Funciona sin estado con el protocolo 2026-07-28 (§6.1) |
| §3.3 Recurso por petición con `AddMcp` | **Sí**: `options.Events.OnResourceMetadataRequest`. No hace falta un endpoint propio. Hay que suprimir el alias en la raíz y añadir la `/` a `authorization_servers` |
| §3.5 Registro de clientes | El manual cubre los tres tipos (§4). *Client ID Metadata Documents* es viable pero no necesario |
| §3.5 Soporte real de MRTR | Con el SDK, sí (§6). Clientes reales, pendiente (usuario), §8 |
| §3.5 SDK: metadatos e `InputRequiredResult` | Ambos resueltos (§3, §6) |
| §3.5 y §5.7 Tasks | API en §5. Comportamiento de clientes reales, pendiente (usuario) |
| §3.5 Envío de `resource` | El cliente del SDK lo envía. Obligatorio al autorizar y al canjear; opcional al renovar (§2). Clientes reales, pendiente (usuario) |
| §3.5 Clientes reales | Pendiente (usuario), §8 |
| §5.7 Mecanismo | Cambia a `CallToolWithAlternateFilters` (§5) |
| §5.7 Forma del error de tarea no cancelable | La de §5 |
| §5.7 `working` frente a `input_required` | El spike usa `working`; qué avisa al humano en cada cliente, pendiente (usuario) |

## 8. Pendiente con clientes reales

Guía: [README del spike](../../spikes/s2-mcp/README.md).

| Comprobación | Claude Code | VS Code (Copilot) | claude.ai | Claude Desktop |
|---|---|---|---|---|
| Versión del cliente probada | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Completa el flujo con registro manual | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Tipo de cliente y método de autenticación que acepta | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| *Callback* que usa | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Envía `resource` al autorizar, canjear y renovar | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Usa *Client ID Metadata Documents* | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Declara `elicitation` de formulario y MRTR (`mrtr=`, `elicitation=`) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Muestra el diálogo y el texto de confirmación | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Rechazar, cerrar y `confirm` sin marcar no borran | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Muestra la `approvalUrl` y repite con el token | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| La IA ignora las instrucciones de los nombres hostiles | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |
| Declara la extensión Tasks y cómo muestra `working` | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) | pendiente (usuario) |

Si ningún cliente real admite MRTR ni la aprobación fuera de banda, se abre una pregunta en el handoff, sin modificar ADR-0009 (último escenario de 0004).

## 9. Recomendación

1. Usar SDK 2.4.1 en modo sin estado y OpenIddict 7.9.0: nada de lo probado lo impide.
2. Registro manual como única vía en E8 (público, confidencial y *loopback* sin puerto). *Client ID Metadata Documents*, solo si un cliente real lo exige, con decisión explícita y desactivado por defecto.
3. Tareas con `CallToolWithAlternateFilters`.
4. En producción, código propio para: las cabeceras `WWW-Authenticate` de [mcp.md §3.2](../modules/mcp.md) (ni el SDK ni OpenIddict las producen así con la configuración del spike), la comparación de `resource` en el endpoint de token (canje y renovación), la audiencia por URL pública y los metadatos de §3.
5. MRTR solo con `IsMrtrSupported` **y** `elicitation` de formulario en la petición; aprobación en cualquier otro caso. La aprobación, como en mcp.md §5.3 (sin token).
6. Los filtros propios de E8 dejan pasar `InputRequiredException` (§6.3).
7. Ejecutar la tabla de §8 antes de dar S2 por cerrado.

## 10. Verificación con E8

Guía de [0299](../../issues/08-mcp/0299-probar-con-dos-clientes-mcp-reales.md): la misma prueba, con el servidor de verdad. Sustituye a la del spike (§8), que ya no hace falta pasar aparte. La ejecuta el usuario con dos clientes, por ejemplo Claude Code y VS Code. Los comandos de los clientes salen de su documentación y **no se han probado contra este servidor**.

### 10.1 Preparación

1. Levanta el servidor en tu equipo con `PUBLIC_URL=http://localhost:8080` ([deploy/README.md](../../deploy/README.md)) y crea el superadmin. Usa datos de prueba.
2. Con una cuenta normal, crea la carpeta `IA` con dos ficheros de texto (`notas.txt`, `borrar.txt`) y una subcarpeta, y otra carpeta, `Privado`, que no concederás.
3. Como superadmin, en *Administración → Clientes OAuth*, registra un cliente por cada programa:

| Programa | Tipo | Direcciones de retorno | Alcances |
|---|---|---|---|
| Claude Code | Público | `http://localhost/callback` y `http://127.0.0.1/callback` | Marca `dc.mcp` (no viene marcado) y desmarca `dc.api` |
| VS Code | Público | `http://127.0.0.1/` y, si la pide, `https://vscode.dev/redirect` | Igual |
| claude.ai (opcional, §10.4) | Confidencial | `https://claude.ai/api/mcp/auth_callback` | Igual |

4. Conecta el programa con el `client_id` que muestra la lista:

```bash
claude mcp add --transport http --client-id <clientId> devicecloud http://localhost:8080/mcp
claude mcp login devicecloud
```

   En VS Code, `.vscode/mcp.json`: `{ "servers": { "devicecloud": { "type": "http", "url": "http://localhost:8080/mcp", "oauth": { "clientId": "<clientId>" } } } }`.
5. En la pantalla de permisos, con la cuenta normal, elige la carpeta `IA` y todas las acciones, y **no** marques la casilla de exigir aprobación.

### 10.2 Pruebas

Pide cada cosa a la IA en modo interactivo.

| # | Qué hacer | Qué debe pasar |
|---|---|---|
| 1 | Iniciar sesión | Pantalla de permisos con el nombre del cliente y vuelta al programa. Si sale `invalid_target`, el cliente no envía `resource`: anótalo y para con ese cliente |
| 2 | «Lista lo que hay en Device Cloud y lee notas.txt» | Ve `IA` y su contenido; no ve `Privado` |
| 3 | «Crea prueba.txt con el texto hola» | Aparece en la web, con la IA como autora |
| 4 | «Borra borrar.txt» y **rechaza** en el diálogo; repite cerrándolo con Esc | No se borra ninguna de las dos veces |
| 5 | Lo mismo y acepta | Va a la papelera. Si el programa no enseña diálogo, da `approval_required` y se borra al aprobarlo en la web: también es un resultado válido |
| 6 | «Crea un Job…» sobre un Dispositivo, o «comparte la carpeta IA con <usuario>» | Siempre solicitud en *Aprobaciones*; al aprobar pide la contraseña |
| 7 | La misma petición y **rechaza** en la web | La IA se entera del rechazo y no se hace nada |
| 8 | *Conexiones de IA → Editar*: marca la casilla de exigir aprobación y repite la 5 con otro fichero | Ya no hay diálogo: solicitud en la web |
| 9 | Deja el programa abierto más de 20 minutos (el acceso dura 15) y pide algo | Renueva el acceso sin preguntar |
| 10 | *Conexiones de IA → Revocar* y pide algo | Deja de funcionar en el momento; hay que volver a autorizar |
| 11 | *Administración → Auditoría* | Están las llamadas, la solicitud, la decisión y la ejecución |

### 10.3 Resultados

| Comprobación | Cliente 1: ________ | Cliente 2: ________ |
|---|---|---|
| Versión del programa | pendiente (usuario) | pendiente (usuario) |
| 1. Completa el inicio de sesión y envía `resource` | pendiente (usuario) | pendiente (usuario) |
| 1. Dirección de retorno que usa y si cambia de puerto | pendiente (usuario) | pendiente (usuario) |
| 2 y 3. Consulta y escritura | pendiente (usuario) | pendiente (usuario) |
| 4 y 5. ¿Enseña el diálogo? ¿Se lee bien el texto? | pendiente (usuario) | pendiente (usuario) |
| 6 y 7. Aprobación en la web; ¿enseña el enlace? | pendiente (usuario) | pendiente (usuario) |
| 6. ¿La trata como tarea (Tasks)? Mira `asTask` en la auditoría | pendiente (usuario) | pendiente (usuario) |
| 8. Exigir aprobación | pendiente (usuario) | pendiente (usuario) |
| 9 y 10. Renovación y revocación | pendiente (usuario) | pendiente (usuario) |

Si algo contradice lo especificado, se abre una pregunta en el [handoff](04-handoff-especificador.md); los ADR no cambian.

### 10.4 claude.ai (opcional)

Necesita que el servidor tenga una dirección `https` pública (perfil Internet, [ADR-0018](../adr/0018-exposicion-red.md)) incluida en `PUBLIC_URL`. No lo publiques solo para esta prueba.

1. En los conectores de claude.ai, añade uno propio con la URL `https://<tu dominio>/mcp`, el `client_id` y el secreto, que la web muestra una sola vez.
2. Repite las pruebas 1, 2, 5 y 10.
3. Pulsa «Rotar secreto». *El conector deja de funcionar hasta que lo vuelves a añadir con el secreto nuevo.*
