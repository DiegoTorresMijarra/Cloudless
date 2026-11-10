---
id: 0240
titulo: Subir los ficheros del móvil, aplicar el límite de subida y completar la Ejecución
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0012, ADR-0013, ADR-0033]
depende_de: [0145, 0231, 0239]
estado: pendiente
---

## Contexto
Subidas, `replan` y `complete` de E6 ([agente-pc.md §4.8](../../docs/modules/agente-pc.md#48-plan-cierre-y-subidas)) con las cifras de Android (**propuesta local, a revisar con S3**) y el límite de subida por Dispositivo de E6. Ver [app-android.md §6.5](../../docs/modules/app-android.md#65-plan-cierre-y-subidas).

## Alcance
- Subidas de las entradas `upload` (y de `GET …/uploads` tras `convertedToUpload` o al reanudar) con como mucho `min(limits.maxConcurrentUploads, MaxParallelUploads = 2)` a la vez, releyendo el fichero del origen.
- Límite de subida del Dispositivo (`device.uploadBandwidthLimitBytesPerSecond` de la respuesta de Jobs) con el limitador compartido de 0231.
- `460` → recalcular el hash y `replan`; `skipped`/`file_changing` → siguiente Ejecución. Errores de tus (`429`, `503`, `410`, `404`, `409 upload_in_progress`, respuesta perdida).
- Pausa por condiciones (comprobadas cada 60 s): el tramo termina en un punto seguro y deja la Ejecución abierta.
- `complete` con como mucho 1000 `clientIssues`; `cancel` con `failed: true` ante un fallo propio irrecuperable; `abandoned` por `max_duration` como continuación.
- `StopSignal` respetada entre trozos.

## Fuera de alcance
- Programar los tramos y el primer plano (0242).

## Criterios de aceptación
```gherkin
Escenario: subidas en paralelo
  Dado 10 entradas upload y maxConcurrentUploads 4
  Cuando se suben
  Entonces nunca hay más de 2 subidas a la vez y todas terminan created

Escenario: hash_mismatch y replan
  Dado una foto editada entre el hash y la subida
  Cuando la subida recibe 460
  Entonces el motor recalcula el hash, llama a replan y sube con el uploadId nuevo

Escenario: condición perdida
  Dado un Job «solo Wi-Fi» y la red cambia a datos móviles a mitad de una subida
  Cuando el motor lo comprueba
  Entonces termina el tramo en un punto seguro sin cancelar la Ejecución en el servidor

Escenario: error, staging lleno
  Dado un 503 staging_full con Retry-After 60
  Cuando el motor sube
  Entonces espera al menos 60 s antes de reintentar sin perder lo confirmado

Escenario: permiso denegado al crear la Versión
  Dado una subida cuyo último PATCH responde 403 node_action_denied
  Cuando termina
  Entonces la entrada queda sin cambios en el índice y el informe la muestra como denied

Escenario: completar con incidencias
  Dado 3 incidencias client_* en la Ejecución
  Cuando todas las subidas terminan
  Entonces el motor llama a complete con las 3 incidencias y guarda el informe
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Paralelismo, límite, `460`, errores de tus, pausa por condiciones, `StopSignal`, `complete` |
| Integración | Contra el servidor en proceso: subida completa y reanudación |

## Notas de diseño
- 0145 (E5, D5) exige `write` sobre el `File` existente también en el backup: cambia el resultado de algunas subidas.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
