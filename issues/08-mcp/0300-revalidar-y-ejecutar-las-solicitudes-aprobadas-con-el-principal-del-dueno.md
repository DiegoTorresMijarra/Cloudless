---
id: 0300
titulo: Revalidar y ejecutar las solicitudes aprobadas con el principal del dueño, ShownOnce y el contexto de auditoría
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0036, ADR-0024, ADR-0025, ADR-0023]
depende_de: [0262, 0267, 0272]
estado: pendiente
---

## Contexto
Sale de dividir 0272 en la revisión del PR #18 (N18). Decisión del usuario sobre [Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11): la acción aprobada se ejecuta con la identidad del dueño en su Sesión `Pwa` y con sus permisos; si no los tiene, falla; nadie gana permisos. **Excepción de orden**: se implementa justo después de 0272 y antes que 0273, y los issues 0284–0299 lo necesitan aunque no lo declaren (tienen número menor). Ver [approvals.md §6.2, §7 y §8](../../docs/modules/approvals.md#62-aprobar).

## Alcance
- Implementación de `IApprovalExecutor` (el puerto que deja 0272), para una solicitud ya en `Executing`:
  1. Credencial solicitante vigente (`GetAiCredentialPrincipalAsync`); si no, `Failed(requester_revoked)`.
  2. **`PrepareAsync` otra vez con el principal actual de la credencial**, que tiene que dar `Ok`: revalida la acción, el alcance y `scope_exceeds_requester` (N1); si no, `Failed` con su código (`out_of_requester_scope`, `node_action_denied`, `scope_exceeds_requester`…).
  3. Huella actual (`FingerprintAsync`) igual a la guardada (incluye el número de ficheros activos del subárbol de una carpeta objetivo, N6); si no, `Failed(approval_target_changed)`.
  4. `ExecuteAsync` con el principal del aprobador dentro de `IAuditContext` (`approvalId`, operación, tipo e id de la credencial, cliente), con `Approvals:ExecutionTimeout` (2 min, como mucho la mitad de `ExecutingStaleAfter`) (N7).
  5. `Executing → Succeeded | Failed` (o desde `Interrupted` si llegó a marcarse); `Public` en `ResultJson`; `ShownOnce` solo en la respuesta de la aprobación, con `Cache-Control: no-store`.
- Para la IA, los fallos que revelarían el directorio (`principal_not_found`, `user_not_found`) se guardan como `execution_failed` en el resultado redactado; el aprobador ve el código real (N5).
- Auditoría `approvals.request.executed` y `.failed`; evento `ApprovalDecided`.

## Fuera de alcance
- La decisión (0272). Las operaciones concretas de cada módulo (0284, 0285, 0287–0290, 0302).

## Criterios de aceptación
```gherkin
Escenario: aprobar y ejecutar
  Dado una solicitud test.noop Pending de un Token de "ana"
  Cuando "ana" la aprueba con los datos correctos desde su Sesión Pwa
  Entonces responde 200 {status: succeeded}, la operación se ejecutó una vez con el principal de "ana" en Sesión Pwa y su entrada de auditoría lleva Details.approvalId y el tipo de credencial

Escenario: objetivo cambiado
  Dado una solicitud sobre el Nodo "Informe.pdf" que después se renombra a "Informe-final.pdf"
  Cuando "ana" la aprueba
  Entonces responde 200 {status: failed, failureCode: approval_target_changed} y no se ejecuta

Escenario: credencial revocada
  Dado que el Token que pidió la solicitud se revoca
  Cuando "ana" la aprueba
  Entonces termina Failed(requester_revoked) sin ejecutar

Escenario: concesión reducida antes de aprobar
  Dado una solicitud de "cli-ia" sobre "Casa/Fotos" y que "ana" reduce la concesión a "Casa/Docs"
  Cuando "ana" la aprueba
  Entonces PrepareAsync con el principal actual da Rejected y termina Failed(out_of_requester_scope)

Escenario: issue_token con una acción ya perdida
  Dado una solicitud de una operación de prueba con la regla de issue_token, scopeActions [read, write], de una concesión que tenía [read, write]
  Y que "ana" reduce esa concesión a [read]
  Cuando "ana" la aprueba
  Entonces termina Failed(scope_exceeds_requester) y no se emite nada

Escenario: el aprobador no tiene permiso
  Dado una operación de prueba cuya ejecución deniega el caso de uso al aprobador
  Cuando "ana" la aprueba
  Entonces termina Failed(node_action_denied) y se audita approvals.request.failed

Escenario: secreto mostrado una vez
  Dado una operación de prueba que devuelve ShownOnce {"secret":"s3"}
  Cuando "ana" la aprueba
  Entonces la respuesta incluye shownOnce con Cache-Control no-store, GET de la solicitud no lo incluye y no aparece en auditoría ni en logs

Escenario: tiempo límite
  Dado ExecutionTimeout 1 s y una operación de prueba que tarda 3 s
  Cuando "ana" la aprueba
  Entonces la ejecución se cancela, su transacción se deshace y termina Failed(timeout)

Escenario: fallo que revelaría el directorio
  Dado una solicitud de prueba cuya ejecución falla con principal_not_found
  Cuando el Token consulta su solicitud con GetApprovalForRequester
  Entonces ve failureCode execution_failed, y el detalle de la PWA muestra principal_not_found
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Cada fila de approvals.md §7 con fakes; orden de las comprobaciones |
| Integración | Ejecución con PostgreSQL, transacción deshecha en el tiempo límite, búsqueda del secreto en BD, auditoría y logs |

## Notas de diseño
- `ExecuteAsync` de cada operación es una transacción o un único caso de uso que hace todos los pasos (N7).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
