---
id: 0003
titulo: Prototipar un servidor MCP mínimo con OAuth de OpenIddict y registro de clientes sin DCR
epica: Spikes previos (S2 MCP)
tipo: spike
tamaño: M
adrs: [ADR-0009, ADR-0008, ADR-0018]
depende_de: []
estado: pendiente
---

## Contexto
ADR-0009 fija el SDK oficial de C# y OAuth con scopes; ADR-0008 fija OpenIddict. Falta confirmar en la práctica cómo se registran los clientes MCP sin Dynamic Client Registration (DCR) y que dos clientes reales completan el flujo. Se ejecuta en la nube salvo la prueba con clientes reales, que requiere clientes MCP instalados (ver 0004).

## Alcance
- Proyecto de spike en `spikes/s2-mcp/` (fuera de la solución de producción): ASP.NET Core con `ModelContextProtocol.AspNetCore` (versión exacta registrada), modo sin estado, endpoint `/mcp`, una tool de solo lectura (`list_children` con datos falsos).
- OpenIddict embebido como servidor de autorización: metadatos (`/.well-known/oauth-authorization-server`, `oauth-protected-resource`), PKCE, scopes por acción.
- Estrategias de registro sin DCR a evaluar y documentar: cliente preregistrado con `client_id` público, Client ID Metadata Documents, y registro manual desde la PWA. Cuál soporta cada cliente MCP real.
- **Lista de comprobación añadida en la revisión del PR #18 de E8 (N12)**: clientes nativos con *loopback* y puerto aleatorio (RFC 8252 §7.3); el conector de claude.ai, que pide `client_id` y secreto a mano, usa el *callback* `https://claude.ai/api/mcp/auth_callback` y necesita el servidor accesible desde Internet (perfil 3 de ADR-0018), y si funciona con un cliente público sin secreto o exige uno confidencial ([Q118](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-11: el servidor admitirá clientes confidenciales, issue 0308; el spike comprueba con cuál completa el flujo y con qué método de autenticación del cliente); y los Client ID Metadata Documents como alternativa al registro manual.
- **Tasks** ([Q114](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-11; corregida en la revisión del PR #19, B2): con la versión del SDK fijada, comprobar que `CallToolWithAlternateHandler` permite devolver un `CreateTaskResult` en modo sin estado solo cuando la petición declara `io.modelcontextprotocol/tasks` en `_meta["io.modelcontextprotocol/clientCapabilities"].extensions` (especificación 2026-07-28, SEP-2663: decide el servidor, petición a petición, sin declaración por tool), cómo se sirven `tasks/get` y `tasks/cancel` con *handlers* propios, y qué clientes reales declaran la extensión; lo usa el issue 0307.
- Documento `docs/research/06-spike-s2-mcp.md` con el flujo observado, errores y recomendación.

## Fuera de alcance
- Tools destructivas, MRTR y aprobación fuera de banda (issue 0004).
- Integración real con el módulo Identity (E1) y catálogo completo de tools (E8).

## Criterios de aceptación
```gherkin
Escenario: cliente autorizado llama a una tool de lectura
  Dado el servidor de spike y un cliente MCP con un token con scope de lectura
  Cuando invoca list_children
  Entonces recibe la lista de datos falsos

Escenario: token sin el scope necesario
  Dado un token sin el scope de lectura
  Cuando invoca list_children
  Entonces la llamada se rechaza (401/403 según el caso) y el rechazo queda registrado en el log del spike

Escenario: registro de cliente sin DCR
  Dado un cliente MCP que no soporta DCR
  Cuando se aplica cada estrategia de registro evaluada
  Entonces el documento anota si el flujo completo funciona, con los pasos manuales necesarios

Escenario: spike fallido o inconcluyente
  Dado que ninguna estrategia de registro completa el flujo con un cliente real, o el SDK no admite el modo previsto
  Cuando se redacta la conclusión
  Entonces se documenta el bloqueo, la versión del SDK y la alternativa propuesta (como pregunta abierta en 04-handoff), sin modificar ADR-0009
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Test automatizado del spike con cliente MCP del SDK y token emitido por OpenIddict (caminos feliz y de scope insuficiente) |
| Manual | Cliente MCP real (documentado en 0004) |

## Notas de diseño
- El spike no se añade a `DeviceCloud.slnx`. Si el SDK exige otra versión de .NET o de paquetes, se anota; no se tocan `Directory.Packages.props` de producción.
- Tokens y secretos de prueba solo en variables de entorno.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
