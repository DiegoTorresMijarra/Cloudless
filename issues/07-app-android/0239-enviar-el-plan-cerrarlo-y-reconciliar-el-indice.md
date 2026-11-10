---
id: 0239
titulo: Enviar el plan por lotes idempotentes, cerrarlo y reconciliar el índice cada 7 días
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0013, ADR-0026, ADR-0033]
depende_de: [0229, 0230, 0238]
estado: pendiente
---

## Contexto
Plan, cierre y continuaciones de E6 ([agente-pc.md §4.8](../../docs/modules/agente-pc.md#48-plan-cierre-y-subidas)) y reconciliación del índice cada 7 días y al cambiar el destino o el nombre de un origen (decisión del usuario U4, [agente-pc.md §4.12](../../docs/modules/agente-pc.md#412-reconciliación-del-índice-con-el-servidor)). Ver [app-android.md §6.5 y §6.7](../../docs/modules/app-android.md#65-plan-cierre-y-subidas).

## Alcance
- Apertura (`resumed` → continuar por la fase del servidor y por `LocalRun`), lotes de `min(batchMaxEntries, 1000)` bajo `batchMaxBytes` con `batchId` **guardado antes** de enviar, plan demasiado grande con `LocalPendingPlan` y Ejecución de continuación (sin bucles), cierre repetido mientras `202`, `409 plan_incomplete`, `507` con `missingBytes` en el estado.
- Índice actualizado por resultado en la misma transacción (`unchanged`, `link` pendiente hasta el cierre, borrados `DeletionReported`).
- Reconciliación (`LocalRun.Kind = FullVerify`): cada 7 días por origen y al cambiar `deviceRootNodeId` o el nombre del origen; plan completo con el hash del índice para lo que no cambió.
- Cada paso guarda su progreso antes de hablar con el servidor para que otro tramo continúe.

## Fuera de alcance
- Subidas y `complete` (0240). Tramos y trabajos (0242).

## Criterios de aceptación
```gherkin
Escenario: plan en tres lotes
  Dado 2500 candidatos
  Cuando se envía el plan
  Entonces se envían 3 lotes con batchId guardado antes de cada envío y el cierre con batchCount 3

Escenario: reanudación tras matar el proceso a mitad de lotes
  Dado dos lotes aceptados y el proceso matado durante el tercero
  Cuando otro tramo continúa
  Entonces POST /api/backup/runs devuelve resumed, se reenvía el tercer lote con el mismo batchId y no se duplica nada

Escenario: error, cuota insuficiente
  Dado un cierre con 507 quota_exceeded
  Cuando el motor lo recibe
  Entonces la Ejecución local termina como fallida, el estado guarda missingBytes y no se reintenta hasta la siguiente pauta

Escenario: reconciliación semanal
  Dado un origen cuya última reconciliación fue hace 8 días
  Cuando vence la pauta
  Entonces se envía el plan completo y el servidor responde unchanged a lo que ya tiene sin transferir nada

Escenario: permiso denegado, Job no autorizado
  Dado un Job que responde 403 job_not_authorized al abrir
  Cuando el motor intenta la Ejecución
  Entonces no la reintenta y la vuelve a mirar en la siguiente consulta de Jobs

Escenario: plan más grande que planMaxEntries
  Dado 250000 candidatos y planMaxEntries 200000
  Cuando se envía el plan
  Entonces se envían 200000 ficheros sin borrados, el resto queda en LocalPendingPlan y se abre una continuación al terminar
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Máquina de fases con `mockwebserver` y los dobles: lotes, reintentos con el mismo `batchId`, `202`, `409`, `507`, continuaciones, reconciliación |
| Integración | Contra el servidor en proceso con una Sesión `Device` real |

## Notas de diseño
- Mismo comportamiento que 0198 (E6) para que los dos agentes den el mismo resultado en el servidor.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
