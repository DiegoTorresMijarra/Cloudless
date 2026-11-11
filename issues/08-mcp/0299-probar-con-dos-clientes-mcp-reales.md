---
id: 0299
titulo: Probar E8 con dos clientes MCP reales y revisar lo provisional de S2
epica: E8 MCP
tipo: test
tamaño: S
adrs: [ADR-0009, ADR-0035, ADR-0036]
depende_de: [0004, 0295, 0297]
estado: pendiente
---

## Contexto
El spike S2 (0003, 0004) prueba un servidor de juguete; este issue repite la prueba con el servidor real de E8 y dos clientes MCP reales, y cierra lo marcado «a revisar con S2». **Lo ejecuta el usuario en local** (necesita clientes MCP instalados); la nube prepara la guía. Ver [mcp.md §3.5](../../docs/modules/mcp.md#35-lo-que-depende-de-s2).

## Alcance
- Lista de comprobación en `docs/research/06-spike-s2-mcp.md` (sección nueva «Verificación con E8»): registro del cliente por el superadmin, consentimiento con alcance, `resource` enviado, tools de consulta, `write_file`, `delete_node` con MRTR (o aprobación si el cliente no lo soporta), una tool sensible por aprobación, revocación de la conexión.
- Además (revisión del PR #18, N12): cliente nativo con *loopback* y **puerto aleatorio** (RFC 8252 §7.3) contra una `redirect_uri` `http://127.0.0.1/…` registrada sin puerto; **conector de claude.ai** con `client_id` y secreto introducidos a mano, *callback* `https://claude.ai/api/mcp/auth_callback` y el servidor en el perfil Internet, registrado como **cliente confidencial** ([Q118](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta: [0308](0308-registrar-clientes-oauth-confidenciales-con-secreto-mostrado-una-vez.md)), incluida una rotación del secreto ([0310](0310-rotar-el-secreto-de-los-clientes-oauth-confidenciales.md)); y, si S2 lo recomendó, *Client ID Metadata Documents*.
- Además (resoluciones del 2026-11-11): con un cliente que declare la extensión **Tasks** en el `_meta["io.modelcontextprotocol/clientCapabilities"].extensions` de sus peticiones (especificación 2026-07-28, SEP-2663; revisión del PR #19, B2), una tool sensible devuelve una tarea que se completa al aprobar en la PWA ([Q114](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), [0307](0307-devolver-las-aprobaciones-como-tareas-mcp.md)); se anota si el cliente declara la extensión en cada petición, cómo muestra una tarea en `working` y si haría falta `input_required`; y aprobar `set_acl` o crear un Job pide la contraseña (Q117, [0306](0306-pedir-la-contrasena-y-mostrar-los-rechazos-del-superadmin-en-la-bandeja.md)).
- Tabla de resultados por cliente y versión; si algo contradice lo especificado, pregunta abierta nueva en el handoff (sin cambiar ADR-0009, ADR-0035 ni ADR-0036).

## Fuera de alcance
- Cambiar el diseño por los resultados (se pregunta antes).

## Criterios de aceptación
```gherkin
Escenario: cliente con MRTR
  Dado un cliente real que soporta MRTR conectado por OAuth
  Cuando el usuario sigue la lista de comprobación
  Entonces delete_node muestra el texto del servidor en el cliente y solo borra al confirmar

Escenario: cliente sin MRTR
  Dado un cliente real sin MRTR
  Cuando llama a delete_node
  Entonces recibe approval_required y el borrado ocurre solo tras aprobar en la PWA

Escenario: cliente que no envía resource
  Dado un cliente real que no envía resource
  Cuando intenta autorizarse
  Entonces recibe invalid_target y el resultado queda anotado como pregunta abierta, sin relajar la audiencia

Escenario: prueba fallida o inconcluyente
  Dado que ningún cliente completa el flujo
  Cuando se redacta la conclusión
  Entonces se documenta qué cliente y versión se probó y se añade una pregunta abierta en el handoff
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Manual | Lista de comprobación con dos clientes reales (**local, usuario**) |

## Notas de diseño
- Propuesta de clientes: los del spike 0004.
- **Excepción de orden** (como 0300): este issue se ejecuta después de 0303–0311, que salen de las resoluciones del 2026-11-11 y tienen número mayor; no se declaran en `depende_de` porque solo se admiten dependencias a números menores.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
