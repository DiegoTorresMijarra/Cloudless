---
id: 0121
titulo: Retener los borrados masivos hasta la confirmación del usuario
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0013, ADR-0020]
depende_de: [0120]
estado: pendiente
---

## Contexto
Decisión del usuario ([Q75](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta): si en una Ejecución se borran **más de 100 ficheros, o más del 20 % de un origen que tenga al menos 50 ficheros** (cifras configurables), **todos** los borrados de la Ejecución quedan pendientes de confirmación del usuario en la PWA y el resto de la Ejecución sigue. E5 hace la pantalla; E4, la API y el estado. Evento `MassDeletionPendingConfirmation` para E9. Ver [backup.md §2.6](../../docs/modules/backup.md#26-borrados-y-borrados-masivos) y [§6.10](../../docs/modules/backup.md#610-borrados-masivos).

## Alcance
- **Base del porcentaje** (decisión del usuario en Q75): al cerrar el plan, si tiene borrados, el cierre de 0113 cuenta con `CountActiveFilesUnderAsync` los `File` activos de cada origen con borrados **antes de la fase de `link`** y los guarda en `BackupRun.SourceActiveFilesAtClose` (columna jsonb y migración en este issue) en la transacción que pasa a `Linking`; un reintento en `Closing` vuelve a contar y en `Linking` reutiliza lo guardado ([backup.md §6.5](../../docs/modules/backup.md#65-cierre-del-plan-y-reserva-de-cuota), paso 6).
- Antes de aplicar los borrados (0120): `MassDeletionPolicy` (0104) con el número de rutas que resuelven a un `File` activo y, por origen, los `File` activos de `SourceActiveFilesAtClose`. Si es masivo, **todos** los borrados de la Ejecución quedan `PendingConfirmation` (Q75) en un `PendingDeletion(Pending)` con sus Nodos; el `Pending` anterior del Job pasa a `Superseded`; evento `MassDeletionPendingConfirmation`; auditoría `backup.deletion.pending`.
- API de backup.md §7.1, solo para el propietario en sesión interactiva: `GET /api/backup/jobs/{id}/pending-deletions`, `GET /api/backup/pending-deletions/{id}`, `POST /api/backup/pending-deletions/{id}/confirm` (`{confirm: true}`) y `POST /api/backup/pending-deletions/{id}/reject`.
- Confirmar: bajo el bloqueo del `PendingDeletion`, comprueba `Pending`; fuera de esa transacción, `TrashFileUnderAsync` de cada Nodo con el principal **del usuario**; anota los que ya no aplican (`not_found`, `outside_source`, `denied`); `Confirmed`; `backup.deletion.confirmed`. Rechazar: `Rejected`, `backup.deletion.rejected`.
- Trabajo `ExpirePendingDeletions` (cada hora; `kind = expire-pending-deletions` en `POST /api/admin/backup/maintenance/{kind}` cuando exista, 0123): `Pending` vencidos (`PendingDeletionExpiryDays`) → `Expired`, `backup.deletion.expired`.
- `Stats.deletionPending` en el informe.
- La decisión se toma una vez por Ejecución y se guarda en `BackupRun.MassDeletionDecision` con el `PendingDeletionId`, bajo el bloqueo de la Ejecución: un reintento de la fase de enlaces la reutiliza (un solo `PendingDeletion` y un solo evento, revisión del PR #9, N13).
- Al confirmar se saltan los Nodos que una Ejecución del Job con `StartedAt` posterior a `PendingDeletion.CreatedAt` vio con la misma `NormalizedKey` del **mismo origen** (entrada `unchanged`, `link` confirmado o subida confirmada): `skipped: seen_by_later_run` (N9, R11). Una Ejecución anterior o en curso cuando se creó el `PendingDeletion` no cuenta.

## Fuera de alcance
- Pantalla de confirmación (E5). Envío del aviso (E9).

## Criterios de aceptación
```gherkin
Escenario: más de 100 ficheros
  Dado un origen con 1000 File y un plan con 150 borrados
  Cuando se procesa el plan
  Entonces no se borra nada, existe un PendingDeletion con 150 Nodos, se publica MassDeletionPendingConfirmation, la Ejecución pasa a Uploading y al completarla stats.deletionPending es 150

Escenario: más del 20 % de un origen con al menos 50 ficheros (Q75)
  Dado un Job con el origen "DCIM" de 200 File y el origen "Docs" de 30 File, y un plan con 60 borrados en "DCIM" y 2 en "Docs"
  Cuando se procesa el plan
  Entonces los 62 borrados quedan pendientes de confirmación, también los 2 de "Docs"

Escenario: el origen se mide antes de los link de la misma Ejecución (Q75)
  Dado el origen "DCIM" con 60 File y un plan que borra 30 rutas (ficheros movidos fuera del origen en el equipo) y añade 100 ficheros cuyo Blob ya tiene "lucia" (link)
  Cuando se procesa el plan
  Entonces SourceActiveFilesAtClose de "DCIM" es 60, los 30 borrados (50 %) quedan pendientes de confirmación y los 100 link se crean

Escenario: un origen pequeño no pide confirmación (Q75)
  Dado un origen con 10 File y un plan con 5 borrados
  Cuando se procesa el plan
  Entonces los 5 van a la papelera sin PendingDeletion

Escenario: el usuario confirma
  Dado un PendingDeletion de 150 Nodos, 2 de ellos ya movidos fuera del origen por el usuario
  Cuando "lucia" llama a POST /api/backup/pending-deletions/{id}/confirm con confirm true
  Entonces 148 Nodos van a la papelera con "lucia" como principal, la respuesta lista 2 como outside_source y se audita backup.deletion.confirmed

Escenario: el usuario rechaza
  Dado un PendingDeletion pendiente
  Cuando "lucia" lo rechaza
  Entonces no se borra nada, queda Rejected y se audita backup.deletion.rejected

Escenario: error, ya no está pendiente
  Dado un PendingDeletion sustituido por otro más reciente del mismo Job
  Cuando "lucia" lo confirma
  Entonces responde 409 pending_deletion_not_pending

Escenario: caducidad
  Dado un PendingDeletion creado hace 15 días
  Cuando corre ExpirePendingDeletions
  Entonces queda Expired sin borrar nada y se audita backup.deletion.expired

Escenario: permiso denegado a la Sesión Device
  Dado el "Móvil" con su Sesión Device
  Cuando llama a POST /api/backup/pending-deletions/{id}/confirm
  Entonces responde 403 interactive_session_required y se audita backup.access.denied

Escenario: permiso denegado a otro usuario
  Dado "pablo" con una Sesión Pwa
  Cuando consulta el PendingDeletion de un Job de "lucia"
  Entonces responde 404 pending_deletion_not_found

Escenario: permiso denegado al superadmin y al admin gestor (Q74)
  Dado un PendingDeletion de un Job de "lucia", el superadmin y un admin con AdminAssignment(admin, "lucia"), ambos con Sesión Pwa
  Cuando cualquiera de los dos llama a POST /api/backup/pending-deletions/{id}/confirm o …/reject
  Entonces responde 404 pending_deletion_not_found, no se borra nada y el PendingDeletion sigue Pending

Escenario: el fichero reaparece antes de confirmar (N9)
  Dado un PendingDeletion con "DCIM/a.jpg" y una Ejecución posterior del Job que lo clasificó unchanged
  Cuando "lucia" confirma
  Entonces "DCIM/a.jpg" sigue activo y la respuesta lo lista con seen_by_later_run

Escenario: un reintento del cierre no duplica el borrado masivo (N13)
  Dado una fase de enlaces que creó el PendingDeletion y cayó antes de responder (gancho)
  Cuando el agente repite el cierre
  Entonces sigue habiendo un solo PendingDeletion y un solo MassDeletionPendingConfirmation
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | (de 0104) umbral en los bordes |
| Aplicación | Retención, sustitución, confirmación, rechazo y caducidad con fakes |
| Integración | PostgreSQL + Storage: plan con borrado masivo, confirmación con Nodos movidos, confirmaciones concurrentes (una sola aplica) |

## Notas de diseño
- Umbral de Q75 (resuelta): más de `MassDeletionMaxFiles` (100) borrados en la Ejecución, o más del `MassDeletionMaxPercent` (20 %) de un origen con al menos `MassDeletionMinSourceFiles` (50) `File` activos; si se supera, quedan pendientes todos los borrados de la Ejecución. Las tres cifras son ajustes de backup.md §9. Los `File` activos del origen se cuentan al cerrar el plan, antes de la fase de `link` (decisión del usuario). Caducidad de 14 días: propuesta local.
- El aviso de E9 lleva un enlace profundo y nunca permite confirmar desde el mensaje (ADR-0020).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
