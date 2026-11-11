---
id: 0286
titulo: Consultar y cancelar sus solicitudes de aprobación desde la IA (get_approval, cancel_approval)
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0036, ADR-0009]
depende_de: [0273, 0274, 0275]
estado: pendiente
---

## Contexto
La IA consulta el resultado de una aprobación por su id y puede retirar las suyas. **Cambio de Q114** (decisión del usuario del 2026-11-11, [Q114](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) resuelta): con un cliente que soporta la extensión Tasks, la solicitud se devuelve además como tarea ([0307](0307-devolver-las-aprobaciones-como-tareas-mcp.md)); estas dos tools siguen valiendo para todos los clientes y su alcance no cambia. Solo ve el resultado redactado. Ver [mcp.md §4.6](../../docs/modules/mcp.md#46-aprobaciones-desde-la-ia).

## Alcance
- `GetApprovalForRequester` y `CancelApproval` en Approvals; tools `get_approval(approvalId)` y `cancel_approval(approvalId)`.
- «Misma credencial»: el mismo Token o la misma concesión (otra Sesión del mismo cliente y usuario vale).

## Fuera de alcance
- Listar todas las solicitudes del usuario (no se expone).

## Criterios de aceptación
```gherkin
Escenario: consultar una aprobada
  Dado una solicitud del Token T aprobada y ejecutada
  Cuando T llama a get_approval
  Entonces recibe status succeeded y result redactado

Escenario: secreto no visible
  Dado una solicitud de issue_token aprobada
  Cuando T llama a get_approval
  Entonces result trae el id y el prefijo del Token emitido y nunca el secreto

Escenario: solicitud de otra credencial
  Dado una solicitud del Token T1
  Cuando el Token T2 del mismo usuario llama a get_approval con su id
  Entonces devuelve approval_not_found

Escenario: otra Sesión de la misma conexión
  Dado una solicitud creada por una Sesión OAuthClient de "ana" con "cli-ia"
  Cuando otra Sesión de "ana" con "cli-ia" llama a get_approval
  Entonces la ve

Escenario: cancelar
  Dado una solicitud Pending de T
  Cuando T llama a cancel_approval
  Entonces queda Cancelled, se audita approvals.request.cancelled y "ana" ya no la ve como pendiente

Escenario: permiso denegado: credencial de otro usuario
  Dado una solicitud Pending del Token T de "ana"
  Cuando un Token de IA de "luis" llama a cancel_approval con su id
  Entonces devuelve approval_not_found, la solicitud sigue Pending y se audita approvals.access.denied

Escenario: cancelar lo ya decidido
  Cuando T cancela una solicitud Rejected
  Entonces devuelve approval_not_pending
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Identidad de la credencial (Token, concesión, otra concesión del mismo usuario) |
| Integración | Tools con el cliente del SDK |

## Notas de diseño
- Necesita la ejecución de 0300 para los escenarios con solicitudes ejecutadas (excepción de orden, ver 0272).
- `get_approval` es barata y no cuenta como cara (0266).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
