---
id: 0198
titulo: Enviar el plan de la Ejecución por lotes idempotentes y cerrarlo
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0013, ADR-0031, ADR-0026]
depende_de: [0188, 0189, 0197]
estado: pendiente
---

## Contexto
El agente sigue el protocolo de E4: abre o reanuda la Ejecución, envía el plan por lotes con `batchId` (reenviar devuelve la misma respuesta), lo cierra y repite el cierre mientras responda `202`. Ver [agente-pc.md §4.8 y §4.9](../../docs/modules/agente-pc.md#48-plan-cierre-y-subidas) y [protocolo-backup.md §4.3–§4.7](../../docs/modules/protocolo-backup.md#43-post-apibackupruns).

## Alcance
- `RunCoordinator` (fases `Planning` y `Closing` de `LocalRun`): apertura con `trigger`, reanudación (`resumed`, fase del servidor, `LocalRun` que no corresponde), lotes dentro de `batchMaxEntries`/`batchMaxBytes` con `batchId` guardado antes de enviar, reenvío idempotente, `409 batch_id_reused` como error del agente.
- Plan demasiado grande: los primeros `planMaxEntries` ficheros sin borrados y una Ejecución de continuación.
- Cierre: `202` con espera, `409 plan_incomplete` con reenvío de lo que falta, `507` con `missingBytes` a `StatusNote`, `200`.
- Actualización del índice en la misma transacción que el resultado: `unchanged` → `Confirmed`; `link` → `Pending` hasta el `200` del cierre; borrados `accepted` → `DeletionReported` tras el cierre.
- Errores por Job: `job_disabled`, `job_target_unavailable`, `job_not_authorized`, `run_limit_exceeded` (`Retry-After`).

## Fuera de alcance
- Subidas, `replan` y `complete` (0199). Pauta (0200).

## Criterios de aceptación
```gherkin
Escenario: plan de 2500 entradas
  Dado 2500 candidatos y batchMaxEntries 1000
  Cuando el agente envía el plan contra el servidor en proceso
  Entonces envía 3 lotes, cierra con batchCount 3 y entryCount 2500, repite el cierre con 202 hasta 200 y los unchanged quedan Confirmed

Escenario: lote reenviado tras una respuesta perdida
  Dado un proxy de pruebas que descarta la respuesta del segundo lote
  Cuando el agente reintenta
  Entonces reenvía el mismo batchId con el mismo cuerpo y recibe la respuesta guardada

Escenario: reanudación tras morir el proceso
  Dado una Ejecución con 2 de 3 lotes aceptados y el proceso muerto
  Cuando el agente vuelve
  Entonces POST /api/backup/runs devuelve resumed true y el agente envía solo el tercer lote y cierra

Escenario: error, cuota insuficiente
  Dado un plan que no cabe en la cuota del usuario
  Cuando el agente cierra el plan
  Entonces recibe 507, no sube nada, deja un StatusNote con missingBytes y la siguiente Ejecución espera a la pauta

Escenario: plan demasiado grande
  Dado 250 000 candidatos y planMaxEntries 200 000
  Cuando el agente prepara la Ejecución
  Entonces envía 200 000 ficheros sin borrados y pide una Ejecución de continuación

Escenario: permiso denegado, el usuario perdió backup.manage
  Dado que "lucia" perdió backup.manage sobre el destino del Job
  Cuando el agente abre la Ejecución
  Entonces recibe 403 job_not_authorized, no ejecuta el Job y lo vuelve a mirar en la siguiente consulta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Fases de `LocalRun` con un cliente falso: cada respuesta del cierre, `batch_id_reused`, plan grande |
| Integración | Contra el servidor en proceso con un proxy que descarta respuestas y un `kill` simulado entre lotes |

## Notas de diseño
- Un Job a la vez por Dispositivo (decisión local, §4.1).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
