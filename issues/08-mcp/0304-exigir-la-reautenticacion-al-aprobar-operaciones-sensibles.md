---
id: 0304
titulo: Exigir una prueba de reautenticación al aprobar las operaciones sensibles y la creación o edición de Jobs
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0037, ADR-0036, ADR-0024]
depende_de: [0272, 0291, 0300, 0303]
estado: pendiente
---

## Contexto
Decisión del usuario sobre [Q117](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (2026-11-11), [ADR-0037](../../docs/adr/0037-reautenticacion-con-contrasena-para-aprobar-operaciones-sensibles.md): aprobar `set_acl`, `issue_token`, `manage_user`, `configure_replication` (cuando exista) y, por D1 (2026-11-11), `create_backup_job` y `update_backup_job` exige la contraseña otra vez; el resto de aprobaciones no. Approvals lo comprueba consumiendo la prueba que emite Identity ([0303](0303-emitir-y-consumir-pruebas-de-reautenticacion-con-la-contrasena.md)). Ver [approvals.md §3.2 y §6.2](../../docs/modules/approvals.md#62-aprobar).

## Alcance
- `IApprovalOperation.RequiresReauthentication` (miembro por defecto `false`, aditivo) y `true` en `authorization.set_ace`, `authorization.remove_ace`, `identity.issue_token`, `identity.manage_user` y, por **decisión del usuario del 2026-11-11** (revisión del PR #19, D1), `backup.create_job` y `backup.update_job`; la constante reservada `replication.configure` (0291) queda en la lista cerrada como sensible. `backup.delete_job` y `backup.cancel_run` no la exigen.
- Paso 4 bis de `ApproveRequest`: `reauthProof` en el cuerpo de `POST /api/approvals/{id}/approve`; sin él, `403 reauthentication_required`; con él, `IReauthenticationVerifier.ConsumeAsync(aprobador, "approval", id, proof)` justo antes de la transición, y `403 reauthentication_invalid` con `reason` si no vale. La solicitud sigue `Pending` en los dos casos.
- `GET /api/approvals/{id}` devuelve `requiresReauthentication`.
- Columna `Reauthenticated` y `Details.reauthenticated` en `approvals.request.approved`.
- Test de catálogo con la **lista cerrada** (`authorization.set_ace`, `authorization.remove_ace`, `identity.issue_token`, `identity.manage_user`, `replication.configure`, `backup.create_job`, `backup.update_job`): todas exigen reautenticación y ninguna otra la exige (amplía el de 0291).

## Fuera de alcance
- Emitir la prueba (0303) y el diálogo de la PWA (0306). Rechazar (nunca la pide).

## Criterios de aceptación
```gherkin
Escenario: aprobar set_acl con la contraseña
  Dado una solicitud set_acl Pending de la IA de "ana" y una prueba válida de "ana" para esa solicitud en su Sesión Pwa
  Cuando "ana" aprueba con If-Match, paramsHash, viewHash y reauthProof
  Entonces la prueba se consume, la solicitud pasa a Executing y se audita approvals.request.approved con reauthenticated true

Escenario: sin prueba
  Dado una solicitud issue_token Pending de la IA de "ana"
  Cuando "ana" la aprueba sin reauthProof
  Entonces responde 403 reauthentication_required, la solicitud sigue Pending y no se ejecuta nada

Escenario: prueba de otra solicitud o ya usada
  Dado una prueba de "ana" emitida para la solicitud B o ya consumida
  Cuando "ana" aprueba la solicitud A manage_user con ella
  Entonces responde 403 reauthentication_invalid con reason other_target o consumed y A sigue Pending

Escenario: permiso denegado: prueba de otro usuario
  Dado una prueba válida de "luis" para la solicitud A de la IA de "ana"
  Cuando "ana" aprueba A con esa prueba
  Entonces responde 403 reauthentication_invalid con reason other_session y se audita identity.reauthentication.proof_rejected

Escenario: operación no sensible
  Dado una solicitud storage.trash_node o backup.delete_job Pending
  Cuando "ana" la aprueba sin reauthProof
  Entonces se aprueba como hasta ahora y requiresReauthentication es false en el detalle

Escenario: crear un Job pide la contraseña
  Dado una solicitud backup.create_job Pending de la IA de "ana" para su portátil
  Cuando "ana" la aprueba sin reauthProof
  Entonces responde 403 reauthentication_required, el Job no se crea y requiresReauthentication es true en el detalle; con una prueba válida para esa solicitud, se crea

Escenario: la prueba se gasta aunque la aprobación falle después
  Dado una solicitud set_acl que caduca entre el detalle y la aprobación
  Cuando "ana" aprueba con una prueba válida
  Entonces responde 409 approval_expired y la misma prueba ya no vale para otro intento

Escenario: catálogo
  Dado una operación sensible registrada sin RequiresReauthentication
  Cuando se ejecutan los tests de catálogo
  Entonces fallan nombrando la operación
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `ApproveRequest` con un doble de `IReauthenticationVerifier`: cada `reason`, ausencia, operación no sensible |
| Integración | Endpoint con PostgreSQL e Identity real: prueba válida, reutilizada y de otra Sesión |
| Arquitectura | Catálogo de `RequiresReauthentication` |

## Notas de diseño
- Consumir la prueba antes de transicionar es decisión local (approvals.md §6.2): una prueba nunca sirve dos veces.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
