---
id: 0242
titulo: Ejecutar las copias en segundo plano por tramos, con servicio en primer plano dataSync y UIDT
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0033]
depende_de: [0006, 0240, 0241]
estado: pendiente
---

## Contexto
ADR-0010: subidas largas en servicio en primer plano `dataSync` (6 h/24 h en Android 15+) y UIDT por evaluar para la primera copia grande lanzada a mano; el motor funciona con la app cerrada. Todo es **propuesta local, a revisar con S3**: este issue espera a la medición 0006 y aplica su resultado. Ver [app-android.md §7.3–§7.5](../../docs/modules/app-android.md#73-tramos-servicio-en-primer-plano-y-uidt).

## Alcance
- `RunWorker` (`CoroutineWorker`, único `devicecloud-run`): ejecuta el motor en un **tramo** de como mucho `SliceMaxDuration` (8 min) y, al llegar, para en un punto seguro y encola el siguiente; se **promueve** a primer plano `dataSync` (`setForeground`, `foregroundServiceType="dataSync"`) si la app está exenta de la optimización de batería o visible; si el sistema lo deniega, sigue por tramos.
- «Copiar ahora» (`runNow`): UIDT en API 34+ (`JobScheduler` con `setUserInitiated(true)`, permiso `RUN_USER_INITIATED_JOBS`, red requerida, notificación con `setNotification`); en API 29–33, servicio en primer plano `dataSync` arrancado con la app visible.
- Notificación de progreso en `backup_progress` con la acción «Detener».
- `onTimeout` de `dataSync` (API 35+) y `onStopped` de WorkManager → `StopSignal`: punto seguro en menos de 5 s, sin cancelar la Ejecución en el servidor; continuación como trabajo normal.
- Manifiesto: permisos `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_DATA_SYNC`, `RUN_USER_INITIATED_JOBS`, `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS`, `POST_NOTIFICATIONS`.
- Ajustar `SliceMaxDuration`, `OnTimeoutStopBudget` y la estrategia con el resultado de 0006 (anotado en el PR).

## Fuera de alcance
- Concesión única y recuperación tras la muerte del proceso (0243). Pantallas (0249).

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
  Entonces el motor para en menos de 5 s en un punto seguro y la Ejecución sigue en un tramo normal sin repetir bytes confirmados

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
| Unidad (Robolectric) | `RunWorker` con `TestListenableWorkerBuilder`: tramos, promoción concedida y denegada, `onStopped` |
| Integración (emulador) | UIDT en API 34+, primer plano en API 29, `onTimeout` simulado (`adb shell cmd activity` o el temporizador de pruebas del sistema), «Detener» |
| Manual (S3) | Duración real de los tramos, Doze y `onTimeout` en el móvil del usuario (0257) |

## Notas de diseño
- Depende de 0006: si la medición desaconseja la estrategia (por ejemplo, el fabricante mata el primer plano), se anota en el PR, se ajustan las cifras y, si cambia la decisión de ADR-0010, se abre una pregunta.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
