---
id: 0241
titulo: Aplicar la pauta de los Jobs con un tick periódico de WorkManager y sus condiciones
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0013, ADR-0033]
depende_de: [0230, 0232, 0236]
estado: pendiente
---

## Contexto
ADR-0010: programación con WorkManager (mínimo 15 min) y las restricciones «solo Wi-Fi» y «solo cargando» de la pauta. Cálculo de la pauta de E6 ([agente-pc.md §5](../../docs/modules/agente-pc.md#5-pauta-y-condiciones)). Ver [app-android.md §7.1 y §7.2](../../docs/modules/app-android.md#71-pauta-con-workmanager).

## Alcance
- `Scheduler` en `:engine`: vencimientos de `interval` (desde el inicio de la última Ejecución terminada, reloj de pared) y `cron` simple con zona IANA; disparo perdido recuperado una sola vez; salto del reloj detectado con `elapsedRealtime`; pautas de menos de 15 min tratadas como 15 min; reconciliación semanal; `runRequested` que salta las condiciones.
- Adaptador `WorkManagerScheduler` en el plugin: trabajo periódico único `devicecloud-tick` (15 min, red conectada, `KEEP`) que consulta los Jobs con `If-None-Match` y encola `devicecloud-run` (`KEEP`) con las restricciones del Job vencido (`UNMETERED` o `CONNECTED`, `setRequiresCharging`); política de reintento exponencial de 30 s solo para fallos de red; `Retry-After` como retraso inicial.
- Inicialización: la concha y el arranque del proceso vuelven a asegurar el tick (tras «forzar detención» o una actualización).
- `refreshJobs()` para que el puente pida los Jobs al momento.
- El tick no abre Ejecuciones si `RunGate` (0232) está ocupado: encola `devicecloud-run` con `KEEP` y el trabajo comprobará la concesión al empezar.

## Fuera de alcance
- Lo que hace el trabajo de la Ejecución (tramos, primer plano, UIDT: 0242).

## Criterios de aceptación
```gherkin
Escenario: Job vencido con Wi-Fi
  Dado un Job «solo Wi-Fi» de intervalo 60 min cuya última Ejecución empezó hace 61 min
  Cuando corre el tick
  Entonces encola devicecloud-run con la restricción de red no medida

Escenario: cron con zona horaria y cambio de hora
  Dado un Job cron "0 3 * * *" en Europe/Madrid
  Cuando el reloj pasa el cambio de hora de octubre
  Entonces vence una sola vez a las 03:00 locales

Escenario: recuperación única
  Dado el móvil apagado durante 3 disparos de un cron diario
  Cuando vuelve y corre el tick
  Entonces se encola una sola Ejecución

Escenario: runRequested salta las condiciones
  Dado un Job «solo cargando» con runRequested y el móvil sin cargar
  Cuando corre el tick
  Entonces encola la Ejecución sin la restricción de carga

Escenario: error, sin red
  Dado el móvil sin red
  Cuando debería correr el tick
  Entonces WorkManager lo difiere y no se hace ninguna petición

Escenario: permiso denegado, Job desactivado
  Dado un Job desactivado en la PWA
  Cuando corre el tick
  Entonces no se encola nada para ese Job

Escenario: tras forzar la detención
  Dado la app forzada a detenerse desde Ajustes
  Cuando el usuario la vuelve a abrir
  Entonces el tick vuelve a estar programado
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Vencimientos (intervalo, cron, zona, recuperación única, salto de reloj, 15 min mínimo) con el reloj controlable |
| Unidad (Robolectric) | `WorkManagerTestInitHelper`: trabajos únicos, restricciones, reintentos, reprogramación al arrancar |

## Notas de diseño
- `TickInterval` 15 min es el mínimo de WorkManager (ADR-0010); «Ejecutar ahora» desde la PWA llega en el siguiente tick o al momento con `refreshJobs()`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
