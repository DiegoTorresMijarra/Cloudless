---
id: 0258
titulo: Ajustar la estrategia y las cifras del segundo plano con el resultado de la medición S3
epica: E7 App Android
tipo: feature
tamaño: S
adrs: [ADR-0010, ADR-0033]
depende_de: [0006, 0242]
estado: pendiente
---

## Contexto
Decisión del usuario para E7: especificar ya con cifras provisionales y revisarlas con S3. En la revisión del PR #16 (B4) la mecánica del segundo plano (0242) dejó de esperar a la medición; este issue es lo único de código que espera a 0006: aplica su resultado (`docs/research/07-spike-s3-android.md`) a la estrategia y a las cifras. Ver [app-android.md §7 y §15](../../docs/modules/app-android.md#7-ejecución-en-segundo-plano).

## Alcance
- Leer el resultado de 0006 y decidir, con las reglas de app-android.md §7.3, si se mantiene la estrategia (tramos de WorkManager, promoción a `dataSync` con exención o con la app visible, UIDT para «Copiar ahora» en API 34+).
- Ajustar en `EngineSettings` `SliceMaxDuration`, `OnTimeoutStopBudget`, `MaxParallelUploads`, `UploadChunkMaxBytes` y `TokenRequestTimeout`, y actualizar app-android.md §7 y §15 con las cifras medidas.
- Si la medición desaconseja la estrategia (por ejemplo, el fabricante mata el servicio en primer plano o UIDT no se comporta como se espera), **no** cambiar ADR-0010 ni ADR-0033: abrir una pregunta en el handoff con la propuesta.
- Proponer como pregunta abierta, si la medición lo pide, cambios en `DeviceRefreshReuseLeeway` (servidor) o en los límites de tus de 0132.

## Fuera de alcance
- La lista de comprobación con la app de E7 en el móvil real (0257, que va después de este issue).

## Criterios de aceptación
```gherkin
Escenario: cifras ajustadas con la medición
  Dado el resultado de 0006 con la duración real de los tramos y del primer plano en Android 15
  Cuando se aplican los valores medidos
  Entonces EngineSettings y app-android.md §15 tienen las cifras nuevas, marcadas como medidas, y las pruebas de 0242 y 0255 siguen en verde

Escenario: estrategia confirmada
  Dado una medición que confirma tramos, dataSync y UIDT
  Cuando se revisa la estrategia
  Entonces no cambia el código de 0242 salvo las cifras y el PR lo anota

Escenario: error, medición que desaconseja la estrategia
  Dado una medición en la que el fabricante mata el servicio dataSync a los pocos minutos
  Cuando se revisa la estrategia
  Entonces se abre una pregunta en el handoff con la propuesta, sin editar ADR-0010 ni ADR-0033, y las cifras provisionales siguen vigentes

Escenario: spike fallido o inconcluyente
  Dado un resultado de 0006 marcado como inconcluyente
  Cuando se va a ajustar
  Entonces no se cambia ninguna cifra y el PR enlaza la pregunta abierta de 0006

Escenario: permiso denegado a cambiar el servidor desde este issue
  Dado que la medición pide otra gracia del refresh
  Cuando se prepara el cambio
  Entonces no se toca DeviceRefreshReuseLeeway: se propone como pregunta abierta
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM y Robolectric) | Las pruebas de 0242 con las cifras nuevas |
| Integración (emulador) | Las de 0255 con las cifras nuevas |

## Notas de diseño
- 0257 (lista de comprobación en el móvil real) se ejecuta después de este issue aunque no lo declare, porque 0258 se creó con un número mayor en la revisión del PR #16.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
