---
id: 0119
titulo: Completar la Ejecución con su informe, liberar la reserva y publicar sus eventos
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0013, ADR-0020]
depende_de: [0118]
estado: pendiente
---

## Contexto
Decisiones del usuario: `BackupRun` guarda contadores (vistos, `unchanged`, `link`, subidos, bytes, borrados y errores por código) y la lista de entradas con error (máximo 1000); auditoría del inicio y del fin de la Ejecución; eventos `BackupRunCompleted` y `BackupRunFailed` para E9. Ver [backup.md §2.7](../../docs/modules/backup.md#27-informe-de-la-ejecución), [§6.9](../../docs/modules/backup.md#69-completar-la-ejecución) y [§8](../../docs/modules/backup.md#8-eventos-y-auditoría).

## Alcance
- `CompleteRun` y `POST /api/backup/runs/{id}/complete {clientIssues[]?}` en `Uploading` (`409 plan_not_finished` en `Planning`; idempotente si ya terminó bien).
- Sincronización de las entradas `upload` sin resultado con `IIngestQueries.GetManyAsync` (eventos perdidos); las no completadas quedan `NotUploaded`.
- `Stats` completos y `RunIssue` (hasta 1000, errores y avisos, rutas `<Origen>/<ruta>` y nunca `ClientPath`), con los `client_*` del agente dentro del mismo límite.
- Estado `Completed` o `CompletedWithErrors`. `Job.LastSuccessfulRunAt` y `OverdueSince = null` con `Completed`, o con `CompletedWithErrors` si se confirmó **al menos un `link` o una subida**, o si no había entradas nuevas (todas `unchanged`) y ninguna terminó en `denied`; en otro caso el Job sigue atrasado (decisión del usuario en [Q78](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; R9).
- `RunTerminator` (0111): cancela las subidas sin completar, libera la reserva, publica `BackupRunCompleted` y audita `backup.run.finished` con el resumen.
- Respuesta con el informe (`RunReport` de 0108).

## Fuera de alcance
- Borrados en el informe (0120 y 0121 añaden sus contadores). Consulta de Ejecuciones desde la PWA (0127).

## Criterios de aceptación
```gherkin
Escenario: Ejecución sin errores
  Dado una Ejecución en Uploading con 2 unchanged, 3 linked y 2 subidas confirmadas
  Cuando el agente llama a POST /api/backup/runs/{id}/complete
  Entonces responde 200 con status completed y stats (seen 7, unchanged 2, linked 3, uploaded 2), la reserva queda Released, se publica BackupRunCompleted y se audita backup.run.finished

Escenario: Ejecución con errores
  Dado una Ejecución con una entrada name_conflict, una Skipped(file_changing) y una subida sin terminar
  Cuando el agente la completa con un clientIssue client_unreadable
  Entonces el estado es completed_with_errors, la subida pendiente queda not_uploaded y cancelada en Ingest, y el informe lista las cuatro incidencias

Escenario: tope de incidencias
  Dado una Ejecución con 1500 entradas con error
  Cuando se completa
  Entonces RunIssue guarda 1000, errorsByCode cuenta las 1500 y el informe marca truncated

Escenario: evento de Ingest perdido
  Dado una subida Committed en Ingest cuyo UploadCommitted no llegó a Backup
  Cuando se completa la Ejecución
  Entonces la entrada cuenta como subida y no como not_uploaded

Escenario: error, el plan no ha terminado
  Dado una Ejecución en Planning
  Cuando el agente llama a complete
  Entonces responde 409 plan_not_finished

Escenario: complete repetido
  Dado una Ejecución completed
  Cuando el agente vuelve a llamar a complete
  Entonces recibe el mismo informe y no se publica otro evento

Escenario: permiso denegado, Ejecución de otro Dispositivo
  Dado una Ejecución del "PC" de "lucia"
  Cuando el "Móvil" llama a su complete
  Entonces responde 404 run_not_found y se audita backup.access.denied

Escenario: todas las entradas fallan (Q78)
  Dado una Ejecución cuyas entradas acaban todas en error
  Cuando se completa
  Entonces el estado es completed_with_errors y LastSuccessfulRunAt no cambia

Escenario: todo unchanged pero un borrado denegado (Q78)
  Dado una Ejecución cuyas entradas de fichero son todas unchanged y con un borrado que terminó en denied
  Cuando se completa
  Entonces el estado es completed_with_errors y LastSuccessfulRunAt no cambia
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `CompleteRun` con fakes: estados, contadores, tope, idempotencia, eventos |
| Integración | PostgreSQL + Storage + Ingest: reserva liberada, subidas canceladas y staging borrado |

## Notas de diseño
- `backup.run.finished` es el resumen por Ejecución que [Q43](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) dejaba a E4; no sustituye a la auditoría por Versión de Storage.
- Regla del atraso de Q78 (confirmada por el usuario): `CompletedWithErrors` solo cuenta si se confirmó algún `link` o subida, o si todo era `unchanged` sin ningún `denied`. La liberación de la reserva es por titular y la limpieza termina con `CleanupCompletedAt` (N8).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
