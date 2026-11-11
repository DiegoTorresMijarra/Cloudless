---
id: 0272
titulo: Aprobar y rechazar solicitudes, solo el dueño en Sesión Pwa, y ejecutar con su principal
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0036, ADR-0024, ADR-0025, ADR-0023]
depende_de: [0262, 0267, 0271]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11): solo el dueño de la credencial aprueba, en una Sesión `Pwa`; la acción se ejecuta con su identidad y sus permisos; nadie gana permisos. Ver [approvals.md §6.2, §7 y §8](../../docs/modules/approvals.md#62-aprobar).

## Alcance
- `POST /api/approvals/{id}/approve` (`If-Match` + `{paramsHash}`) y `POST /api/approvals/{id}/reject` (`If-Match`), solo Sesión `Pwa`.
- Comprobaciones en orden: dueño (ajena → `404`; superadmin → `403 approval_owner_only`); `paramsHash`; transición condicional con caducidad; revalidación de la credencial (`GetAiCredentialPrincipalAsync`), del alcance (`read` de cada objetivo con el principal de la IA) y de la huella (`FingerprintAsync`); ejecución con el principal del aprobador dentro de `IAuditContext` (`approvalId`, operación, credencial, cliente); resultado `Public` guardado y `ShownOnce` solo en la respuesta (`Cache-Control: no-store`).
- Auditoría `approvals.request.approved`, `.rejected`, `.executed`, `.failed`; evento `ApprovalDecided`.

## Fuera de alcance
- Consulta (0273), trabajos periódicos (0274), pantalla (0292).

## Criterios de aceptación
```gherkin
Escenario: aprobar y ejecutar
  Dado una solicitud test.noop Pending de un Token de "ana" en la versión 1
  Cuando "ana" envía approve con If-Match "1" y el paramsHash correcto desde su Sesión Pwa
  Entonces responde 200 {status: succeeded}, la operación se ejecutó una vez con el principal de "ana" en Sesión Pwa y la entrada de auditoría de la operación lleva Details.approvalId

Escenario: doble aprobación
  Dado la misma solicitud
  Cuando dos peticiones approve llegan a la vez
  Entonces una ejecuta y la otra recibe 409 approval_not_pending, y la operación se ejecuta una sola vez

Escenario: aprobar algo caducado
  Dado una solicitud creada hace 61 minutos
  Cuando "ana" la aprueba
  Entonces responde 409 approval_expired, queda Expired y no se ejecuta nada

Escenario: el aprobador no es el dueño
  Dado una solicitud de la IA de "ana"
  Cuando "luis" (admin gestor de "ana") la aprueba
  Entonces responde 404 approval_not_found y se audita approvals.access.denied

Escenario: el superadmin no aprueba en nombre de otro
  Cuando el superadmin la aprueba desde su Sesión Pwa
  Entonces responde 403 approval_owner_only

Escenario: fuera de la Sesión Pwa
  Dado un Token de IA de "ana"
  Cuando llama a POST /api/approvals/{id}/approve
  Entonces responde 403 interactive_session_required

Escenario: parámetros distintos de los vistos
  Cuando "ana" aprueba con un paramsHash distinto
  Entonces responde 409 approval_params_mismatch y la solicitud sigue Pending

Escenario: objetivo cambiado entre la petición y la aprobación
  Dado una solicitud sobre el Nodo "Informe.pdf" que después se renombra a "Informe-final.pdf"
  Cuando "ana" la aprueba
  Entonces responde 200 {status: failed, failureCode: approval_target_changed} y no se ejecuta

Escenario: credencial revocada
  Dado que el Token que pidió la solicitud se revoca
  Cuando "ana" la aprueba
  Entonces termina Failed(requester_revoked) sin ejecutar

Escenario: el objetivo salió del alcance de la IA
  Dado que "ana" reduce la concesión del cliente y el Nodo objetivo queda fuera
  Cuando aprueba la solicitud de ese cliente
  Entonces termina Failed(out_of_requester_scope)

Escenario: el aprobador no tiene permiso
  Dado una operación cuya ejecución deniega el caso de uso al aprobador
  Cuando "ana" la aprueba
  Entonces termina Failed(node_action_denied) y se audita approvals.request.failed

Escenario: secreto mostrado una vez
  Dado una operación de prueba que devuelve ShownOnce {"secret":"s3"}
  Cuando "ana" la aprueba
  Entonces la respuesta incluye shownOnce, GET de la solicitud no lo incluye y no aparece en auditoría ni en logs

Escenario: rechazar
  Cuando "ana" rechaza una solicitud Pending con If-Match
  Entonces responde 204, queda Rejected y no se ejecuta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada fila de approvals.md §7 con fakes |
| Integración | Endpoints con PostgreSQL; carreras reales (doble aprobación, aprobar y caducar con reloj controlado, aprobar y cancelar) |

## Notas de diseño
- La ejecución es síncrona en la petición de la PWA, dentro de `ToolTimeout` del módulo que la ejecuta; si el proceso cae, 0274 la marca `Interrupted`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
