# Spike S2 - Servidor MCP mínimo con OAuth de OpenIddict y registro de clientes sin DCR

Objetivo (ADR-0009, ADR-0035, handoff S2): comprobar el SDK MCP de C# en modo sin estado con OpenIddict embebido, cómo se registran los clientes sin Dynamic Client Registration y cómo se sirven las aprobaciones como tareas.

Issues: `issues/00-spikes/0003-...` (este código) y `issues/00-spikes/0004-...` (destructivas, MRTR y aprobación; pendiente, sobre el mismo código). Resultados: [`docs/research/06-spike-s2-mcp.md`](../../docs/research/06-spike-s2-mcp.md).

## Estado

- **Issue 0003: parte automatizada hecha.** La prueba con clientes reales está pendiente (usuario).
- **Issue 0004: pendiente.** `start_approval_probe` y `ApprovalStore` solo sirven para probar las tareas; no hay tool destructiva, MRTR ni aprobación.

No forma parte de `DeviceCloud.slnx` y tiene su propio `Directory.Packages.props`.

## Contenido

| Ruta | Para qué |
|---|---|
| `server/Program.cs`, `server/SpikeSettings.cs` | Composición y configuración |
| `server/OAuth/` | OpenIddict (SQLite), consentimiento, registro de clientes y *Client ID Metadata Documents* |
| `server/ClientMetadata.cs` | Descarga del documento de metadatos con las protecciones contra SSRF |
| `server/Mcp/` | `/mcp` como recurso protegido, tools y tareas |
| `tests/` | Tests de integración (xUnit + `WebApplicationFactory`) |

## Tests

```bash
dotnet test spikes/s2-mcp/tests/S2.Spike.Tests.csproj -c Release
```

No necesitan Docker ni red.

## Arrancar el servidor

```bash
export Spike__ConsentPassword="$(openssl rand -hex 16)"
dotnet run --project spikes/s2-mcp/server -- --urls http://localhost:5080
```

| Variable | Por defecto | Para qué |
|---|---|---|
| `Spike__ConsentPassword` | se genera y se escribe en el log | Contraseña del consentimiento y del registro de clientes |
| `Spike__PublicUrls` | `http://localhost:5080` | URLs públicas separadas por `;`; la primera es la canónica |
| `Spike__DatabasePath` | `s2-mcp.db` en el directorio temporal | SQLite de OpenIddict |
| `Spike__ClientIdMetadataDocuments` | `true` | Admitir *Client ID Metadata Documents* |

Las claves de firma se generan en cada arranque: los tokens no sobreviven a un reinicio. Los clientes registrados sí, con los recursos de las `PublicUrls` de ese momento; si cambian, borra la base y regístralos de nuevo.

## Registrar un cliente (simula el registro manual desde la PWA)

```bash
curl -sS http://localhost:5080/spike/clients \
  -H "X-Spike-Password: $Spike__ConsentPassword" -H 'Content-Type: application/json' \
  -d '{"type":"loopback","name":"Claude Code","redirectUris":["http://localhost/callback","http://127.0.0.1/callback"]}'
```

| `type` | Cliente | `redirectUris` |
|---|---|---|
| `loopback` | público nativo | `http` de *loopback*, **sin puerto** |
| `public` | público | `https` |
| `confidential` | con secreto (se muestra solo en la respuesta) | `https`, p. ej. `https://claude.ai/api/mcp/auth_callback` |

La ruta del *callback* que usa cada cliente real hay que confirmarla en su documentación o en el log del intento; la del ejemplo es ilustrativa.

Recurso MCP: `{PublicUrl}/mcp`. En la pantalla de consentimiento se escribe la contraseña del spike.

## Probar con clientes reales (pendiente, usuario)

Para un cliente en la misma máquina basta `http://localhost:5080`. Para claude.ai hace falta una URL HTTPS alcanzable desde Internet: un túnel o *proxy* inverso hacia el puerto 5080 y `Spike__PublicUrls=https://<host público>`. El servidor atiende `X-Forwarded-Proto` y `X-Forwarded-Host` solo si el *proxy* conecta desde la propia máquina.

El spike es para pruebas puntuales: un usuario falso, sin límites de peticiones. Apágalo y cierra el túnel al terminar.
