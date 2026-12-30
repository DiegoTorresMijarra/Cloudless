# Relevo de la E8 (MCP y aprobaciones)

Estado a 2026-12-30, 22:50 UTC. Se borra al cerrar la épica, antes de la CI final. Rama: `epica-08-impl`.

## CI
- Última completa: 52844124100 sobre `fdf15632`. Pasa todo salvo una prueba inestable de E6 (`LinuxTrashTests`, `umount` ocupado), corregida en `b68f30e7`. Falta una completa sobre lo integrado después.

## Hecho
Todo el servidor (29 tools, OAuth, consentimiento, aprobaciones, límites, auditoría, tareas) y la PWA (aprobaciones, consentimiento, conexiones, clientes confidenciales). Integrados: 0003, 0004, 0032, 0038, 0259–0294, 0300–0311.

## Queda
| Issue | Qué | Estado |
|---|---|---|
| Q159 (a) | `create_folder` y `move_node` negados a la IA en un `DeviceRoot` | En curso |
| 0295 | Contrato MCP en `tests/Contracts/Mcp`, con los casos de 0302 y 0307 | En curso, tras Q159 |
| 0296 | Seguridad, un caso por fila de mcp.md §11 | En curso |
| 0297 | E2E completo; sustituye `approvals-stub.ts` por solicitudes reales | En curso |
| 0298 | Cobertura de la auditoría de E8 | Sin empezar; tras 0295 |
| 0299 | Clientes reales | Del usuario |
| Cierre | Revisión final, bancos con la máquina libre (0094, con y sin 0259/0262), CI completa, métricas, PR | Sin empezar |

## Decisiones y esperas del usuario
- No se une a `master` hasta que lo diga. Se le propuso unir con `Mcp:Enabled` apagado de fábrica, o esperar a su prueba; sin respuesta. También que haga solo 0299 en vez de la prueba de S2.
- Falta su visto bueno a la licencia de `XmpCore` (Q155) antes de `master`.
- Abiertas con decisión provisional: Q150, Q151, Q153, Q154, Q156, Q157, Q158, Q159.
- Se le ofreció un PR aparte con la corrección de E1: cancelar el cambio de contraseña tras guardar dejaba abiertas otras Sesiones.

## Decisiones del PM que no están en un trailer
- Carrera en `move_node`: pueden aparecer lectores nuevos entre la comprobación y el movimiento directo. Aceptada; la vía de aprobación sí está cubierta.
- Rotar el secreto: una Sesión autorizada con el viejo justo alrededor del commit podría sobrevivir. Aceptada.
- `restore_from_trash` no pregunta aunque el padre tenga lectores nuevos: así lo dice la especificación.
- 0297 usa un cliente JSON-RPC mínimo en TypeScript, no el del SDK, para no añadir una dependencia npm.

## Patrones de fallo de la revisión intermedia
`JsonElement` libre en contratos; texto ajeno sin `Clean`/`Quote`; el mismo dato en la huella y en `viewHash`; «vigente» sin mirar usuario y cliente; token de la petición después del commit; servicios usados tras cerrar su ámbito; reglas copiadas por módulo; `GetRawText()` en aserciones; formas de respuesta escritas a mano en la PWA; secretos de un solo uso perdidos en vuelo; pruebas de límites y de auditoría agregada con el reloj real.

## Fallos de épicas anteriores encontrados
- E1: `rehash` que deshacía un cambio de contraseña; Sesión abierta con la contraseña antigua; *cookie* antigua válida; cancelar tras guardar; enlaces de un solo uso visibles tras cerrar sesión.
- E2 y siguientes: auditoría y eventos perdidos al cancelar tras el commit (resto en Q151); recuentos agregados inestables.
- E6: `QueryPendingDeletions` admitía una Sesión OAuth en el caso de uso; limpieza de `umount`. E7: tres pruebas de Android inestables.

## Cuentas (§7.3)
CI completas fallidas hasta ahora: 4 (52771860937, 52802861667, 52817583380, 52844124100). Consumo de la sesión: 305,6 M de entrada; workers, 182,3 M (58 k de contexto medio); PM, 111,2 M (257 k).
