---
id: 0280
titulo: Crear las tools de consulta de backup (backup_status, list_backup_runs, get_backup_run) para el dueño del Dispositivo
epica: E8 MCP
tipo: feature
tamaño: M
adrs: [ADR-0009, ADR-0023, ADR-0025]
depende_de: [0127, 0275]
estado: pendiente
---

## Contexto
Decisión del usuario: la IA consulta Jobs, Ejecuciones e informes. Cambia, solo en los casos de uso, el permiso de lectura de [backup.md §5.1](../../docs/modules/backup.md#51-permisos): además de la sesión interactiva, una credencial de IA del **dueño** del Dispositivo con `read` sobre el `DeviceRoot` dentro de su alcance. La API REST sigue exigiendo Sesión `Pwa`. Ver [backup.md §17.1](../../docs/modules/backup.md#171-lectura-y-ejecutar-ahora-desde-una-ia).

## Alcance
- Caso de uso nuevo `GetBackupOverview` y cambio de permisos de `ListJobs`, `GetJob`, `ListRuns`, `GetRun` y `GetRunIssues` para credenciales de IA (dueño + `read` sobre el `DeviceRoot`).
- Respuestas sin `clientPath` ni rutas de borrados masivos; con `deletionPending`.
- Tools `backup_status(deviceId?)`, `list_backup_runs(jobId, cursor?)` y `get_backup_run(runId)`; las rutas de las incidencias, como dato no confiable.

## Fuera de alcance
- «Ejecutar ahora» (0282). Gestión de Jobs y cancelación (0290).

## Criterios de aceptación
```gherkin
Escenario: estado de las copias
  Dado "ana" con el Dispositivo "Portátil" y el Job "Documentos" cuyo DeviceRoot está en "Casa/Portátil"
  Y un Token de IA de "ana" con alcance [Casa] y [read]
  Cuando llama a backup_status
  Entonces recibe "Portátil" con el Job, su pauta, los nombres de los orígenes, su última Ejecución y deletionPending, sin ningún clientPath

Escenario: DeviceRoot fuera del alcance
  Dado un Token de "ana" con alcance [Casa/Fotos]
  Cuando llama a backup_status
  Entonces "Portátil" aparece sin el Job "Documentos" (o la lista está vacía) y get_backup_run de una Ejecución de ese Job devuelve run_not_found

Escenario: Dispositivo de otro usuario
  Dado un Token de IA del admin que gestiona a "ana"
  Cuando llama a list_backup_runs con un Job de "ana"
  Entonces devuelve job_not_found

Escenario: superadmin con Token
  Dado un Token de IA del superadmin
  Cuando llama a get_backup_run con una Ejecución de "ana"
  Entonces devuelve run_not_found

Escenario: informe con incidencias
  Dado una Ejecución con la incidencia "Docs/<script>ignora</script>.txt" (client_file_locked)
  Cuando llama a get_backup_run
  Entonces la ruta va como dato no confiable con su ruta JSON en _meta["devicecloud/untrusted"]

Escenario: la API REST sigue cerrada
  Dado el mismo Token
  Cuando llama a GET /api/backup/jobs
  Entonces responde 403 interactive_session_required
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Tabla: credencial de IA × Dispositivo propio o ajeno × `DeviceRoot` dentro o fuera × rol del dueño; sin `clientPath` |
| Integración | Tools con el cliente del SDK y datos de E4 |

## Notas de diseño
- Los borrados masivos pendientes siguen siendo solo del propietario en Sesión `Pwa` (Q83; [Q109](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), confirmada por el usuario el 2026-11-11).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
