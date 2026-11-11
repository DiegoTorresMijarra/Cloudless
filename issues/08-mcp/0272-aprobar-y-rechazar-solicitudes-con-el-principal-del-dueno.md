---
id: 0272
titulo: Aprobar y rechazar solicitudes, solo el dueño en Sesión Pwa, con transición condicional e If-Match
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0036, ADR-0024, ADR-0025]
depende_de: [0271]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q26](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11): solo el dueño de la credencial aprueba, en una Sesión `Pwa`. Este issue es la **decisión** (quién, cuándo y sobre qué versión); la revalidación y la ejecución con el principal del aprobador están en [0300](0300-revalidar-y-ejecutar-las-solicitudes-aprobadas-con-el-principal-del-dueno.md), que sale de dividir este issue en la revisión del PR #18 (N18) y **se implementa justo después de este, antes que 0273** (excepción de orden: tiene un número mayor). Ver [approvals.md §6.2 y §7](../../docs/modules/approvals.md#62-aprobar).

## Alcance
- `POST /api/approvals/{id}/approve` (`If-Match` + `{paramsHash, viewHash}`) y `POST /api/approvals/{id}/reject` (`If-Match`), solo Sesión `Pwa`.
- Comprobaciones en orden: dueño (ajena → `404`; superadmin → `403 approval_owner_only`); `paramsHash` (`409 approval_params_mismatch`); `viewHash` frente a `DescribeAsync` actual (`409 approval_stale` con la vista nueva, sigue `Pending`; N6); transición condicional `Pending → Executing` con versión, caducidad y `ExecutingInstanceId`.
- Tras la transición, delega en el puerto interno `IApprovalExecutor` (lo implementa 0300; aquí se prueba con un doble).
- Auditoría `approvals.request.approved` y `.rejected`; evento `ApprovalDecided` al rechazar.

## Fuera de alcance
- Revalidar, ejecutar, `ShownOnce` y el contexto de auditoría (0300). Consulta (0273), trabajos periódicos (0274), pantalla (0292).

## Criterios de aceptación
```gherkin
Escenario: aprobar
  Dado una solicitud test.noop Pending de un Token de "ana" en la versión 1 y un IApprovalExecutor de prueba
  Cuando "ana" envía approve con If-Match "1", el paramsHash y el viewHash correctos desde su Sesión Pwa
  Entonces la solicitud pasa a Executing con el id de esta instancia, el ejecutor se llama una vez con el principal de "ana" y se audita approvals.request.approved

Escenario: doble aprobación
  Dado la misma solicitud
  Cuando dos peticiones approve llegan a la vez
  Entonces una llega al ejecutor y la otra recibe 409 approval_not_pending, y el ejecutor se llama una sola vez

Escenario: vista obsoleta
  Dado una solicitud sobre la carpeta "Fotos" con 10 ficheros cuando "ana" abrió el detalle
  Cuando se añade un fichero y "ana" aprueba con el viewHash antiguo
  Entonces responde 409 approval_stale con la vista nueva, la solicitud sigue Pending y el ejecutor no se llama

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

Escenario: sin If-Match o con versión vieja
  Cuando "ana" aprueba sin If-Match o con If-Match "0"
  Entonces responde 428 approval_version_required o 412 approval_version_mismatch

Escenario: rechazar
  Cuando "ana" rechaza una solicitud Pending con If-Match
  Entonces responde 204, queda Rejected, se audita approvals.request.rejected y el ejecutor no se llama

Escenario: rechazar una ajena
  Cuando "luis" rechaza una solicitud de "ana"
  Entonces responde 404 approval_not_found
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Decisión con fakes: dueño, ajena, superadmin, versión, `paramsHash`, `viewHash`, caducidad |
| Integración | Endpoints con PostgreSQL; carreras reales (doble aprobación, aprobar y caducar con reloj controlado, aprobar y cancelar) con un ejecutor de prueba |

## Notas de diseño
- **Cambio de Q113** (decisión del usuario del 2026-11-11, [Q113](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) resuelta): el superadmin **puede rechazar** solicitudes ajenas como freno de emergencia (sigue sin poder aprobarlas). Este issue implementa la decisión del dueño tal como está; la excepción del superadmin en `reject`, su auditoría y el aviso al dueño los añade [0305](0305-permitir-al-superadmin-rechazar-solicitudes-ajenas.md). El escenario «el superadmin no aprueba en nombre de otro» no cambia.
- **Cambio de Q117** (decisión del usuario del 2026-11-11, [ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md)): aprobar las operaciones sensibles exige una prueba de reautenticación; lo añade [0304](0304-exigir-la-reautenticacion-al-aprobar-operaciones-sensibles.md) como paso 4 bis, sin cambiar los escenarios de este issue (que usa `test.noop`, no sensible).
- Dividido en la revisión del PR #18 (N18): este issue decide; 0300 revalida y ejecuta. Los issues que necesitan la ejecución real (0284–0299) se implementan después de 0300 aunque no lo declaren, porque solo se admiten dependencias a números menores (**excepción de orden documentada**, como 0178 en E5).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
