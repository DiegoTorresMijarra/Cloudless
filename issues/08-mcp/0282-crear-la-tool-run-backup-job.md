---
id: 0282
titulo: Crear la tool run_backup_job para pedir «ejecutar ahora» desde una IA
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0009, ADR-0013]
depende_de: [0110, 0280]
estado: pendiente
---

## Contexto
Decisión del usuario: la IA puede pedir «ejecutar ahora» sin aprobación. Solo marca el Job; el agente lo recoge en su siguiente consulta (E4). Ver [backup.md §17.1](../../docs/modules/backup.md#171-lectura-y-ejecutar-ahora-desde-una-ia).

## Alcance
- `RequestRunNow` acepta una credencial de IA del dueño del Dispositivo con `backup.manage` sobre el `DeviceRoot` del Job dentro de su alcance.
- Tool `run_backup_job(jobId)`; auditoría `backup.job.run_requested` con el principal de la IA.

## Fuera de alcance
- Crear, editar o borrar Jobs y cancelar Ejecuciones (0290).

## Criterios de aceptación
```gherkin
Escenario: ejecutar ahora
  Dado un Token de IA de "ana" con [read, backup.manage] sobre "Casa" y su Job "Documentos" activo
  Cuando llama a run_backup_job
  Entonces recibe runRequestedAt, el agente ve runRequested en su siguiente GET /api/backup/device/jobs y se audita backup.job.run_requested con principal Token

Escenario: sin backup.manage
  Dado un Token con [read]
  Cuando llama a run_backup_job
  Entonces devuelve node_action_denied

Escenario: Job desactivado
  Dado el Job desactivado
  Cuando llama a run_backup_job
  Entonces devuelve job_disabled

Escenario: Dispositivo revocado
  Dado el Dispositivo revocado
  Cuando llama a run_backup_job
  Entonces devuelve device_not_active

Escenario: Job de otro usuario
  Cuando llama con un Job de "luis"
  Entonces devuelve job_not_found
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `RequestRunNow` con credencial de IA (tabla de permisos) |
| Integración | Tool con el cliente del SDK y la consulta del agente simulado |

## Notas de diseño
- Idempotente: pedirlo dos veces antes de que el agente lo recoja deja una sola marca.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
