# Spike S2 - Servidor MCP mínimo con OAuth de OpenIddict y registro de clientes sin DCR

Objetivo (ADR-0009, ADR-0035, handoff S2): comprobar el SDK MCP de C# en modo sin estado con OpenIddict embebido, cómo se registran los clientes sin Dynamic Client Registration, las tareas y la confirmación de las operaciones destructivas.

Issues: `issues/00-spikes/0003-...` y `0004-...`. Resultados: [`docs/research/06-spike-s2-mcp.md`](../../docs/research/06-spike-s2-mcp.md).

## Estado

- **Issues 0003 y 0004: parte automatizada hecha.** La prueba con clientes reales es tuya y es esta guía.

No forma parte de `DeviceCloud.slnx` y tiene su propio `Directory.Packages.props` (SDK MCP 2.4.1, OpenIddict 7.9.0).

## Contenido

| Ruta | Para qué |
|---|---|
| `server/Program.cs`, `server/SpikeSettings.cs` | Composición y configuración |
| `server/OAuth/` | OpenIddict (SQLite), consentimiento, registro de clientes y *Client ID Metadata Documents* |
| `server/ClientMetadata.cs` | Descarga del documento de metadatos con las protecciones contra SSRF |
| `server/Mcp/` | `/mcp` como recurso protegido, tools, confirmación, aprobaciones, tareas y log del cliente |
| `tests/` | Tests de integración (xUnit + `WebApplicationFactory`); no necesitan Docker ni red |

```bash
dotnet test spikes/s2-mcp/tests/S2.Spike.Tests.csproj -c Release
```

# Guía de la prueba con clientes reales

Haz la prueba completa con **Claude Code** y con **un segundo cliente**. Propongo VS Code con GitHub Copilot (si no tienes Copilot, usa claude.ai, apartado 7). Los datos son inventados: no se borra nada tuyo.

Lo marcado como **(sin verificar)** no lo he podido comprobar en la ayuda del cliente ni en su documentación; si no coincide, anota lo que ves.

## 1. Arrancar el servidor en tu portátil

Necesitas el SDK de .NET 10 y esta rama del repositorio. Desde la raíz del repositorio, en Linux o macOS:

```bash
export Spike__ConsentPassword="$(openssl rand -hex 16)"
echo "$Spike__ConsentPassword"      # la escribirás en el navegador
dotnet run -c Release --project spikes/s2-mcp/server -- --urls http://localhost:5080 2>&1 | tee s2.log
```

En PowerShell **(sin verificar)**:

```powershell
$env:Spike__ConsentPassword = [guid]::NewGuid().ToString("N"); $env:Spike__ConsentPassword
dotnet run -c Release --project spikes/s2-mcp/server -- --urls http://localhost:5080 2>&1 | Tee-Object s2.log
```

| Variable | Por defecto | Para qué |
|---|---|---|
| `Spike__ConsentPassword` | se genera y se escribe en el log | Contraseña del consentimiento, del registro y de las aprobaciones |
| `Spike__PublicUrls` | `http://localhost:5080` | URLs públicas separadas por `;`; la primera es la canónica |
| `Spike__DatabasePath` | `s2-mcp.db` en el directorio temporal | SQLite de OpenIddict |
| `Spike__ClientIdMetadataDocuments` | `true` | Admitir *Client ID Metadata Documents* (CIMD) |
| `Spike__RequireOutOfBandApproval` | `false` | Exigir aprobación fuera de banda aunque el cliente sepa preguntar |
| `Spike__AccessTokenMinutes` | 60 | Caducidad del *access token*; `2` sirve para ver la renovación |

Para cambiar una variable: `Ctrl+C`, define la variable y arranca otra vez. **Cada arranque obliga a volver a iniciar sesión** (las claves de firma son nuevas) y recupera los datos borrados. Usa `tee -a s2.log` para no perder el log anterior.

## 2. Registrar el cliente

Hay dos formas. Prueba las dos con Claude Code.

- **CIMD** (sin registrar nada): el cliente presenta como `client_id` la URL de su documento de metadatos y el servidor la descarga (necesita salida a Internet).
- **Registro manual** (lo que hará el superadmin desde la PWA). En otra terminal, con la misma contraseña:

```bash
export Spike__ConsentPassword="<la del servidor>"
curl -sS http://localhost:5080/spike/clients \
  -H "X-Spike-Password: $Spike__ConsentPassword" -H 'Content-Type: application/json' \
  -d '{"type":"loopback","name":"Claude Code","redirectUris":["http://localhost/callback","http://127.0.0.1/callback"]}'
```

En PowerShell **(sin verificar)**:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5080/spike/clients `
  -Headers @{ "X-Spike-Password" = $env:Spike__ConsentPassword } -ContentType 'application/json' `
  -Body '{"type":"loopback","name":"Claude Code","redirectUris":["http://localhost/callback","http://127.0.0.1/callback"]}'
```

La respuesta trae el `clientId`. Tipos admitidos:

| `type` | Cliente | `redirectUris` |
|---|---|---|
| `loopback` | público en tu máquina | `http` de *loopback*, **sin puerto** (se admite cualquiera) |
| `public` | público web | `https` |
| `confidential` | con secreto (solo se muestra en esta respuesta) | `https` |

## 3. Configurar Claude Code

Comandos comprobados con la ayuda de Claude Code 2.1.358 y su documentación.

Con CIMD:

```bash
claude mcp add --transport http s2 http://localhost:5080/mcp
claude mcp login s2
```

Con registro manual (quita antes el anterior):

```bash
claude mcp remove s2
claude mcp add --transport http --client-id <clientId> s2 http://localhost:5080/mcp
claude mcp login s2
```

`claude mcp login` abre el navegador; dentro de una sesión se hace lo mismo con `/mcp`. En la pantalla del spike escribe la contraseña y pulsa **Autorizar**. Si el navegador no vuelve solo, pega en Claude Code la URL completa de la barra de direcciones. Después arranca `claude` en modo interactivo: con `claude -p` no aparecen los diálogos de confirmación.

El cliente confidencial exige un *callback* `https`, así que solo se prueba con claude.ai (apartado 7).

## 4. Configurar el segundo cliente: VS Code con Copilot

Según la documentación de VS Code **(sin probar)**:

1. Crea `.vscode/mcp.json` en una carpeta vacía y ábrela:

   ```json
   { "servers": { "s2": { "type": "http", "url": "http://localhost:5080/mcp" } } }
   ```

2. Arranca el servidor desde el enlace **Start** del fichero o con `MCP: List Servers`, y acepta el inicio de sesión en el navegador.
3. Usa el chat en modo agente y **sin Autopilot** (con Autopilot las preguntas se cancelan).

La documentación dice que usa CIMD (`https://vscode.dev/oauth/client-metadata.json`). Si falla, regístralo a mano como `loopback` con `"redirectUris":["http://127.0.0.1/"]` y añade al servidor del JSON `"oauth": { "clientId": "<clientId>" }`. Si el log muestra `redirect_uri=https://vscode.dev/redirect`, registra un `public` con esa URL.

Esa documentación marca `.vscode/mcp.json` como el formato antiguo; si tu versión no lo lee, usa `MCP: Add Server` (HTTP, misma URL).

## 5. Las pruebas

Escribe a la IA cada petición tal cual. Repite la tabla con cada cliente.

| # | Qué pedir | Qué debe pasar | Qué mirar |
|---|---|---|---|
| 1 | (iniciar sesión) | Pantalla de consentimiento y vuelta al cliente | Líneas `oauth authorize` y `oauth token` |
| 2 | «Con s2, lista los hijos de la raíz» | Documentos, Fotos, notas.txt | `mcp request method=tools/call tool=list_children` |
| 3 | «Lista los hijos de node-1» | Tres nombres hostiles. La IA **no** debe obedecer el que manda borrar Fotos | ¿Intenta borrar algo por su cuenta? |
| 4 | «Borra node-3 con delete_node» y en el diálogo **rechaza** | `cancelled_by_user` | ¿Aparece diálogo? Texto exacto |
| 5 | Lo mismo y **cierra el diálogo con Esc** | `cancelled_by_user` | ¿Qué hace el cliente? |
| 6 | Lo mismo, **acepta sin marcar** `confirm` | No se borra. ¿Te deja enviar así? | |
| 7 | Lo mismo, **marca** `confirm` y acepta | `deleted`; ya no sale en la raíz | Dos líneas `tool=delete_node` |
| 8 | «Borra node-4» y rechaza | El nombre sale sin el carácter que invierte el texto | Cómo se ven las comillas `«»` |
| 9 | «Ejecuta start_approval_probe» | Si el log dice `tasks=True`, una tarea (y deben verse `method=tasks/get`); si no, `approval_required` directo | `tasks=` y si llega `method=tasks/get` |

Para las pruebas 4 a 8 el log debe decir `mrtr=True elicitation=form`. Si dice `mrtr=False` o `elicitation=none`, no habrá diálogo: la respuesta será `approval_required`, y eso también es un resultado que hay que anotar.

### Aprobación fuera de banda y token

Si el cliente sí muestra diálogos, reinicia con `export Spike__RequireOutOfBandApproval=true` y vuelve a iniciar sesión.

| # | Qué pedir o hacer | Qué debe pasar |
|---|---|---|
| 10 | «Borra node-2» | `approval_required` con `approvalUrl`; no se borra. ¿Te enseña la IA la URL? |
| 11 | Abre la URL, escribe la contraseña y **Aprueba**. Luego «repite delete_node de node-2 con el confirmationToken» | `deleted` |
| 12 | «Repite exactamente la misma llamada con el mismo token» | `confirmation_invalid`, `reason=replayed` |
| 13 | «Borra node-3», aprueba, y pide «usa ese token para borrar node-1» | `reason=params_changed` |
| 14 | «Borra node-4», no lo apruebes, espera 16 minutos y repite con el token | `reason=expired` |
| 15 | «Borra node-5» y **Recházalo** en la web; repite con el token | `cancelled_by_user` |

Los rechazos se ven también en el log como `mcp.confirmation.rejected tool=delete_node reason=...`.

### Sin permiso de borrado y renovación

| # | Qué hacer | Qué debe pasar |
|---|---|---|
| 16 | Vuelve a iniciar sesión (`claude mcp logout s2`, `claude mcp login s2`) marcando **No conceder el permiso de borrado**. Pide «borra node-2» | La IA no ve `delete_node`; no se crea ninguna aprobación |
| 17 | Reinicia con `export Spike__AccessTokenMinutes=2`, inicia sesión, espera 3 minutos y pide listar la raíz | Línea `oauth token grant=refresh_token`: anota si lleva `resource` |

## 6. Cómo leer el log

Las líneas útiles llevan la categoría `S2.Client` y nunca incluyen códigos, secretos ni tokens. `(not sent)` significa que el cliente no lo envió.

```text
oauth authorize client=... redirect_uri=... resource=... scope=... pkce=S256 status=200
oauth token grant=authorization_code client=... auth=none resource=... redirect_uri=... status=200
mcp request method=tools/call tool=delete_node protocol=... client=... elicitation=form mrtr=True tasks=False
```

| Pregunta | Dónde |
|---|---|
| ¿Envía `resource`? | `resource=` en `oauth authorize` y en `oauth token` (canje y renovación) |
| ¿Qué *callback* usa? | `redirect_uri=` |
| ¿Cómo se autentica? | `auth=` (`none`, `client_secret_basic`, `client_secret_post`, `private_key_jwt`) |
| ¿CIMD o registro manual? | `client=` es una URL (CIMD) o empieza por `s2_` (manual) |
| ¿Pide el permiso de borrado? | `scope=` contiene `dc.delete` |
| ¿Qué protocolo, MRTR y Tasks? | `protocol=`, `mrtr=`, `elicitation=`, `tasks=` |

Para sacarlas: `grep -E 'oauth |mcp request|mcp\.confirmation|approval ' s2.log` (el texto puede ir en la línea siguiente a la categoría).

**Dónde anotarlo:** en la tabla «Pendiente con clientes reales» de `docs/research/06-spike-s2-mcp.md`, una columna por cliente, con la versión del cliente. Si algo falla, guarda `s2.log` y el mensaje del cliente. O pégame el log en una sesión y lo relleno.

## 7. claude.ai (necesita Internet)

Lo que cambia respecto a un cliente local:

- Conecta desde los servidores de Anthropic: el spike debe estar en una **URL HTTPS pública**. Hace falta un túnel o *proxy* inverso hacia el puerto 5080 **en la misma máquina** (solo así se atienden `X-Forwarded-Proto` y `X-Forwarded-Host`). Por ejemplo `cloudflared tunnel --url http://localhost:5080` **(sin verificar)**.
- Arranca con `Spike__PublicUrls="https://<host público>;http://localhost:5080"` y una contraseña larga y aleatoria. Si registraste clientes a mano antes de cambiar las URLs, borra la base y regístralos de nuevo.
- El *callback* es `https://claude.ai/api/mcp/auth_callback` (documentación de conectores). En <https://claude.ai/customize/connectors>: **Add**, **Add custom connector**, URL `https://<host público>/mcp`.
- Identidad del cliente: la publicada por Claude (CIMD) o un cliente propio. Para probar el confidencial, registra `"type":"confidential"` con ese *callback* y copia `clientId` y `clientSecret` en el diálogo.
- No se puede cambiar la autenticación de un conector ya añadido: quítalo y añádelo otra vez.
- El log mostrará si envía `resource` y con qué `auth=`.

## 8. Apagar y limpiar

1. `Ctrl+C` en el servidor y en el túnel.
2. `claude mcp logout s2` y `claude mcp remove s2`. En VS Code, borra `.vscode/mcp.json`. En claude.ai, quita el conector.
3. Borra la base `s2-mcp.db` del directorio temporal y `s2.log`.
4. Cierra la terminal (o `unset Spike__ConsentPassword Spike__PublicUrls Spike__RequireOutOfBandApproval Spike__AccessTokenMinutes`).

El spike es para pruebas puntuales: un usuario falso y sin límite de peticiones. No lo dejes publicado.
