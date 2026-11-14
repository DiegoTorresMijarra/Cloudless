---
id: 0318
titulo: Avisar de Ejecuciones fallidas o con errores, completadas, Jobs atrasados y borrados masivos pendientes
epica: E9 Notificaciones
tipo: feature
tamaño: M
adrs: [ADR-0038, ADR-0013, ADR-0020]
depende_de: [0121, 0125, 0316]
estado: pendiente
---

## Contexto
Decisión del usuario: Ejecución fallida o con errores, Job atrasado y borrados masivos pendientes activados; «Ejecución completada» existe pero desactivada por defecto. Ver [notifications.md §2.1](../../docs/modules/notifications.md#21-tipos) y [backup.md §18](../../docs/modules/backup.md#18-ampliaciones-de-e9).

## Alcance
- `IBackupEventHandler<BackupRunFailed>`: `Severity = Error` o `EndReason = cancelled_by_superadmin` → `backup.run_failed`; el resto, nada.
- `BackupRunCompleted`: `CompletedWithErrors` → `backup.run_failed` («con errores: {n} errores»); `Completed` → `backup.run_completed` (si está activado) y cierra el grupo de fallos del Job.
- `BackupJobOverdue` → `backup.job_overdue` al propietario (el agregado del sistema es 0324).
- `MassDeletionPendingConfirmation` → `backup.mass_deletion_pending` solo al propietario (Q83), enlace `job`, sin acción.
- Nombre del Dispositivo con `IIdentityQueries.GetDeviceSummaryAsync`; nunca nombre del Job, de los orígenes ni `clientPath`.

## Fuera de alcance
- Avisos locales del motor Android (E7).

## Criterios de aceptación
```gherkin
Escenario: Ejecución fallida
  Dado el "Portátil" de "ana"
  Cuando se publica BackupRunFailed con Severity Error y EndReason quota_exceeded
  Entonces "ana" recibe «Backup de «Portátil» fallido: cuota superada» con enlace a /runs/{runId}

Escenario: con errores
  Cuando se publica BackupRunCompleted con CompletedWithErrors y 3 errores
  Entonces el resumen es «Backup de «Portátil» con errores: 3 errores» sin rutas ni nombres de ficheros

Escenario: completada desactivada por defecto
  Cuando se publica BackupRunCompleted con Completed
  Entonces no se crea aviso; y cierra el grupo de fallos del Job

Escenario: cancelada por el propio usuario
  Cuando se publica BackupRunFailed con Severity Warning y EndReason cancelled_by_user
  Entonces no se crea aviso

Escenario: borrados masivos
  Cuando se publica MassDeletionPendingConfirmation con FileCount 150
  Entonces "ana" recibe «150 borrados del backup de «Portátil» esperan tu confirmación…» con enlace a /jobs/{jobId}

Escenario: permiso denegado, el admin gestor no recibe
  Dado "luis", admin gestor de "ana"
  Cuando falla el backup de "ana"
  Entonces "luis" no recibe aviso

Escenario: error, Dispositivo ya borrado de la consulta
  Dado que GetDeviceSummaryAsync no encuentra el Dispositivo
  Cuando se avisa
  Entonces el texto usa «un Dispositivo» y el manejador no falla
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla evento × estado × `Severity` × `EndReason` → tipo o nada; ausencia de nombres de Job y rutas |

## Notas de diseño
- `{motivo}` sale de un catálogo cerrado de `EndReason`; un código desconocido da «error».

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
