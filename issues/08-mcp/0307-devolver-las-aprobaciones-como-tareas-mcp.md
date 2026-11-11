---
id: 0307
titulo: Devolver las solicitudes de aprobación como tareas MCP a los clientes que soportan Tasks
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0036]
depende_de: [0003, 0004, 0284, 0286, 0291]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q114](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11): si el cliente soporta la extensión Tasks (`io.modelcontextprotocol/tasks`), una tool que acaba en solicitud de aprobación devuelve una tarea que se completa al aprobar, rechazar o caducar; si no, se mantiene `approval_required` con `get_approval` ([0286](0286-consultar-y-cancelar-aprobaciones-desde-la-ia.md)). ADR-0009 ya preveía Tasks. El estado de la tarea es la propia solicitud de Approvals. Lo que depende del SDK y de los clientes reales es **a revisar con S2** (0003, 0004). Ver [mcp.md §5.7](../../docs/modules/mcp.md#57-aprobaciones-como-tareas-extensión-tasks-q114) y [approvals.md §6.7](../../docs/modules/approvals.md#67-solicitudes-como-tareas-de-mcp-q114).

## Alcance
- Activar la extensión con un almacén propio sobre Approvals (`ApprovalTaskStore : IMcpTaskStore`, *singleton*, sin estado en memoria) o con *handlers* propios de `tasks/*` y un filtro de resultado alternativo, según lo que fije S2 para la versión del SDK.
- Tarea solo cuando el cliente la pide **y** la tool acaba en solicitud (las de §4.5 y las de dos capas que van por aprobación); el resto responde de forma síncrona o declara que no admite tareas.
- Validación y `PrepareAsync` antes de crear la tarea; un error sale como resultado normal, sin tarea.
- `tasks/get` con la correspondencia de estados de mcp.md §5.7, `pollInterval` (`Mcp:Tasks:PollInterval`, 10 s) y `ttl`; `tasks/cancel` → `CancelByRequesterAsync`; `tasks/update` y `tasks/list`, no.
- `IApprovalsFacade.RequestAsync(..., deliverAsTask)` y columna `DeliveredAsTask` (Approvals).
- Aislamiento por credencial y regla del `404`; `asTask` en `mcp.tool.called`.

## Fuera de alcance
- Tools de larga duración (import, réplica): E10/E11.
- Cambiar MRTR o el camino sin Tasks.

## Criterios de aceptación
```gherkin
Escenario: aprobación como tarea
  Dado un cliente MCP del SDK que anuncia Tasks y un Token de IA de "ana" con requireOutOfBandApproval
  Cuando llama a delete_node como tarea
  Entonces recibe una tarea con taskId = approvalId en estado working con el mensaje de aprobación, y la solicitud tiene DeliveredAsTask

Escenario: la tarea se completa al aprobar
  Dado esa tarea
  Cuando "ana" la aprueba en la PWA y el cliente consulta tasks/get
  Entonces la tarea está completed con el resultado redactado de la tool

Escenario: rechazo y caducidad
  Cuando "ana" la rechaza, o pasa una hora sin decidir
  Entonces tasks/get devuelve completed con isError true y code approval_rejected o approval_expired

Escenario: cancelar desde el cliente
  Cuando el cliente llama a tasks/cancel sobre una tarea working
  Entonces la solicitud queda Cancelled, la tarea cancelled y se audita approvals.request.cancelled

Escenario: permiso denegado: tarea de otra credencial
  Dado una tarea creada por el Token T1 de "ana"
  Cuando el Token T2 o un Token de "luis" llama a tasks/get o tasks/cancel con su id
  Entonces recibe la misma respuesta que para una tarea inexistente y la solicitud no cambia

Escenario: error al pedir no crea tarea
  Cuando la llamada como tarea apunta a un Nodo fuera del alcance
  Entonces recibe node_not_found como resultado normal y no se crea ninguna solicitud

Escenario: cliente sin Tasks
  Dado un cliente que no anuncia Tasks
  Cuando llama a set_acl
  Entonces recibe approval_required como hasta ahora

Escenario: tool sin aprobación pedida como tarea
  Cuando un cliente con Tasks llama a list_children como tarea
  Entonces recibe el resultado de forma síncrona (o el rechazo de tarea que fije S2) y no se crea nada en Approvals
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Correspondencia de estados (tabla completa) |
| Contrato MCP | Cliente del SDK con Tasks contra el servidor en contenedor: crear, consultar, cancelar, aislamiento y cliente sin Tasks |
| Integración | Reinicio del proceso con una tarea pendiente: `tasks/get` sigue respondiendo desde la base de datos |

## Notas de diseño
- **A revisar con S2**: el mecanismo exacto del SDK, que los clientes reales anuncien Tasks, cómo muestran `working` y si alguno necesita `input_required` (mcp.md §5.7). Si S2 lo desmiente, se pregunta antes de implementar.
- No se usa `InMemoryMcpTaskStore`: en modo sin estado y con reinicios, el estado tiene que estar en Approvals.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
