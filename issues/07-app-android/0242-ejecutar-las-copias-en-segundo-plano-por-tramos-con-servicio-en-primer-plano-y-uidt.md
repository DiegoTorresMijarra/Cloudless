---
id: 0242
titulo: Implementar la mecánica del segundo plano por tramos, con servicio en primer plano dataSync y UIDT, con cifras provisionales
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0033]
depende_de: [0236, 0240, 0241]
estado: pendiente
---

## Contexto
ADR-0010: subidas largas en servicio en primer plano `dataSync` (6 h/24 h en Android 15+) y UIDT por evaluar para la primera copia grande lanzada a mano; el motor funciona con la app cerrada. Las cifras son **propuesta local, a revisar con S3**. En la revisión del PR #16 (B4) este issue se dividió: aquí va **la mecánica**, con las cifras provisionales y **sin esperar a S3**; el ajuste de la estrategia y de las cifras con la medición va en 0258 (depende de 0006), y la concesión de una sola Ejecución se adelantó a 0232. Ver [app-android.md §7.3–§7.5](../../docs/modules/app-android.md#73-tramos-servicio-en-primer-plano-y-uidt).

## Alcance
- `RunWorker` (`CoroutineWorker`, único `devicecloud-run`) que toma `RunGate` (0232) al empezar: ejecuta el motor en un **tramo** de como mucho `SliceMaxDuration` (8 min) y, al llegar, para en un punto seguro y encola el siguiente con **`ExistingWorkPolicy.APPEND_OR_REPLACE`** sobre el mismo nombre (revisión del PR #16, N4: con `KEEP`, el siguiente tramo se descartaría mientras el actual sigue en marcha); se **promueve** a primer plano `dataSync` (`setForeground`, `foregroundServiceType="dataSync"`) si la app está exenta de la optimización de batería o visible; si el sistema lo deniega, sigue por tramos.
- «Copiar ahora» (`runNow`): UIDT en API 34+ (`JobScheduler` con `setUserInitiated(true)`, permiso `RUN_USER_INITIATED_JOBS`, red requerida, notificación con `setNotification`); en API 29–33, servicio en primer plano `dataSync` arrancado con la app visible.
- Notificación de progreso en `backup_progress` con la acción «Detener».
- `onTimeout` de `dataSync` (API 35+): el servicio en primer plano **se para ya**, dentro del propio `onTimeout` (N9), y el motor recibe la `StopSignal` y termina **fuera** del primer plano, en un punto seguro, en menos de 5 s; `onStopped` de WorkManager → `StopSignal` igual. Sin cancelar la Ejecución en el servidor; continuación como trabajo normal.
- Manifiesto: permisos `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_DATA_SYNC`, `RUN_USER_INITIATED_JOBS`, `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS`, `POST_NOTIFICATIONS`.
- Todas las cifras (`SliceMaxDuration`, `OnTimeoutStopBudget`…) en `EngineSettings`, para que 0258 las ajuste sin tocar la lógica.

## Fuera de alcance
- Concesión única (0232) y recuperación tras la muerte del proceso (0243). Ajuste con S3 (0258). Pantallas (0249).

## Criterios de aceptación
```gherkin
Escenario: copia de la pauta por tramos sin exención
  Dado una Ejecución que necesita 30 min de subida y la app sin exención de batería ni visible
  Cuando corre en segundo plano
  Entonces avanza en tramos de como mucho 8 min, cada uno continúa donde dejó el anterior y la Ejecución termina completed

Escenario: promoción a primer plano con exención
  Dado la app exenta de la optimización de batería
  Cuando corre un tramo largo
  Entonces se promueve a servicio en primer plano dataSync con la notificación de progreso y no se corta a los 8 min

Escenario: copia iniciada por el usuario en Android 14+
  Dado el usuario pulsa «Copiar ahora» en la app
  Cuando se lanza
  Entonces corre como UIDT con su notificación y sin el límite diario de dataSync

Escenario: error, onTimeout de dataSync
  Dado un servicio dataSync que agota las 6 h en Android 15
  Cuando el sistema llama a onTimeout
  Entonces el servicio en primer plano se para dentro de onTimeout, el motor termina fuera de él en un punto seguro en menos de 5 s y la Ejecución sigue en un tramo normal sin repetir bytes confirmados

Escenario: continuación de tramos sin perder ninguno
  Dado un tramo que llega a los 8 min mientras su RunWorker sigue en marcha
  Cuando encola el siguiente con APPEND_OR_REPLACE
  Entonces el siguiente tramo empieza al terminar el actual, la Ejecución continúa y nunca hay dos tramos a la vez

Escenario: permiso denegado a arrancar en primer plano desde segundo plano
  Dado Android 12+ sin exención y con la app en segundo plano
  Cuando el tramo intenta promoverse
  Entonces promoteToForeground devuelve false y el tramo sigue limitado a 8 min sin error

Escenario: Detener desde la notificación
  Dado una copia en curso
  Cuando el usuario pulsa «Detener»
  Entonces el motor para en un punto seguro y la Ejecución sigue abierta para la siguiente pauta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (Robolectric) | `RunWorker` con `TestListenableWorkerBuilder` y `WorkManagerTestInitHelper`: tramos, continuación con `APPEND_OR_REPLACE`, promoción concedida y denegada, `onStopped` |
| Integración (emulador) | UIDT en API 34+, primer plano en API 29, `onTimeout` simulado (`adb shell cmd activity` o el temporizador de pruebas del sistema) con el servicio parado al momento, «Detener» |

## Notas de diseño
- **No** depende de 0006 (B4): se implementa con las cifras provisionales de app-android.md §15. El ajuste con la medición lo hace 0258 y la comprobación en el móvil real, 0257.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
