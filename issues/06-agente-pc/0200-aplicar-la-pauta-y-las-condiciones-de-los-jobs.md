---
id: 0200
titulo: Aplicar la pauta y las condiciones de los Jobs leídos por pull
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0013, ADR-0031, ADR-0010]
depende_de: [0189, 0191, 0192]
estado: pendiente
---

## Contexto
El servidor no dispara nada: el agente lee sus Jobs por *pull* y aplica su pauta (intervalo o cron simple con zona horaria) y sus condiciones. Decisión del usuario: «solo Wi-Fi» = conexión no medida, «solo cargando» = enchufado y, sin dato, cumplidas. Reloj del PC desajustado: no debe disparar ráfagas. Ver [agente-pc.md §5 y §13](../../docs/modules/agente-pc.md#5-pauta-y-condiciones).

## Alcance
- `JobsPoller`: consulta al arrancar, cada `JobsPollInterval` y tras cada Ejecución, con `If-None-Match`; copia en `JobCopy`; sin red sigue con la última copia.
- `ScheduleEvaluator`: `interval` desde el inicio de la última Ejecución terminada; `cron` de 5 campos en la zona IANA del Job, con la recuperación de un solo disparo perdido; `runRequested`. Los vencimientos van con el **reloj de pared** (o `CLOCK_BOOTTIME`); el monotónico solo detecta saltos, descontando la suspensión (revisión del PR #14, N8).
- `runRequested` salta las condiciones, igual que `run-now` (decisión del agente, N14).
- Vencimiento de la reconciliación de §4.12 (cada 7 días o con `FullVerifyRequired`), que sí respeta las condiciones.
- `DueJobQueue`: un Job a la vez, por orden de vencimiento, sin abrir una Ejecución si ya hay una del mismo Job.
- Condiciones antes de abrir (`Unknown` = cumplida) y desfase con `serverTime` (`StatusNote` si supera `ClockSkewWarning`).

## Fuera de alcance
- El proceso que lo hospeda (0201). `run-now` del CLI (0203).

## Criterios de aceptación
```gherkin
Escenario: intervalo
  Dado un Job con intervalMinutes 60 cuya última Ejecución empezó a las 10:00
  Cuando el reloj de pruebas llega a las 11:00
  Entonces el Job vence una vez

Escenario: sin red sigue con la última copia
  Dado un Job leído y la red caída
  Cuando vence el JobsPollInterval
  Entonces el agente conserva la última JobCopy, sigue aplicando su pauta y reintenta la consulta con If-None-Match al volver la red

Escenario: reconciliación semanal respeta las condiciones
  Dado un Job cuya reconciliación (cada 7 días o FullVerifyRequired) vence con una condición «solo Wi-Fi» no cumplida
  Cuando se evalúa la cola
  Entonces la reconciliación no arranca hasta que se cumple la condición (a diferencia de runRequested, que las salta)

Escenario: un Job a la vez y sin Ejecución duplicada
  Dado dos Jobs vencidos y uno de ellos con una Ejecución ya abierta
  Cuando DueJobQueue decide
  Entonces lanza primero el de vencimiento más antiguo sin Ejecución abierta, uno a la vez, y no abre otra Ejecución para el Job que ya la tiene

Escenario: cron con cambio de hora
  Dado un Job con cron "0 3 * * *" y timeZone "Europe/Madrid"
  Cuando se evalúa la noche del cambio de hora de octubre
  Entonces vence una sola vez a las 03:00 hora local

Escenario: varios disparos perdidos se recuperan una vez
  Dado un Job cada hora y el equipo apagado 5 h
  Cuando el agente arranca
  Entonces abre una sola Ejecución, no cinco

Escenario: runRequested
  Dado que la respuesta de Jobs trae runRequested true para "Fotos", un Job con wifiOnly, y la conexión medida
  Cuando el agente la procesa
  Entonces abre una Ejecución manual de "Fotos" aunque no le toque por la pauta ni se cumpla wifiOnly

Escenario: suspensión del equipo (N8)
  Dado un Job cada hora cuya última Ejecución empezó a las 10:00 y el equipo suspendido de 10:30 a 12:00
  Cuando el equipo despierta
  Entonces el Job vence al despertar (el reloj de pared pasó de las 11:00) y se abre una sola Ejecución

Escenario: condición sin dato
  Dado un Job con wifiOnly y IDeviceConditions que devuelve Unknown
  Cuando vence
  Entonces se ejecuta

Escenario: error, condición no cumplida
  Dado un Job con wifiOnly y la conexión medida
  Cuando vence
  Entonces no abre la Ejecución y la vuelve a evaluar en la siguiente comprobación

Escenario: reloj desajustado
  Dado un serverTime 2 h por delante del reloj local
  Cuando llega la respuesta de Jobs
  Entonces queda un StatusNote de desfase de reloj y no se disparan Ejecuciones de golpe

Escenario: permiso denegado, Sesión inválida
  Dado que el servidor responde 401 y el refresco invalid_grant
  Cuando el poller consulta los Jobs
  Entonces deja de consultar y el estado pasa a RelinkRequired
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Evaluador con `FakeTimeProvider` (intervalo, cron, zonas y cambios de hora, recuperación, saltos de reloj) y cola de vencimientos |
| Integración | Poller contra el servidor en proceso con `ETag` y «ejecutar ahora» desde la API de la PWA |

## Notas de diseño
- El analizador de cron del agente acepta exactamente la gramática que valida el servidor (backup.md §2.2); se comparte la tabla de casos de prueba con 0104.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
