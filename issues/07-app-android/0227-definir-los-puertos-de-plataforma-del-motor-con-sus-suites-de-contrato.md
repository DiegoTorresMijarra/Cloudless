---
id: 0227
titulo: Definir los puertos de plataforma del motor con sus suites de contrato y sus dobles
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0017, ADR-0033]
depende_de: [0224]
estado: pendiente
---

## Contexto
Decisión del usuario: suites de contrato para los puertos de plataforma (ADR-0017). Los puertos están en [app-android.md §2.3](../../docs/modules/app-android.md#23-puertos-de-plataforma); los adaptadores reales llegan en 0228, 0232–0236 y 0251.

## Alcance
- Interfaces en `:engine` (`app.devicecloud.engine.platform`): `SourceReader`, `CredentialStore`, `EngineStateStore`, `DeviceConditions`, `BackgroundScheduler`, `ExecutionContext`, `Notifier`, `UpdateInstaller`, `AppEnvironment` y `EngineClock`, con sus tipos (`SourceProbe`, `SourceEntry`, `MissingCheck` con tres valores `Missing | Present | Unknown`, `ProbeCache`, `RootIdentity`, `ConditionState`, `StopSignal`…); `AppEnvironment` con `processBootId` y `legacyExternalStorage`.
- La suite de `SourceReader` comprueba la **regla B2** (revisión del PR #16): `confirmMissing` solo devuelve `Missing` si una sonda nueva (cacheada por lote) da `Ok` con la misma identidad, el permiso sigue y la carpeta padre existe sin el nombre; en cualquier otro caso, `Unknown`.
- Dobles en `testFixtures` de `:engine`: sistema de ficheros en memoria con volúmenes montables, permisos revocables, versión de MediaStore y fallos de E/S inyectables; credencial en memoria con fallo de guardado; reloj controlable; planificador que registra lo encolado.
- Suites abstractas de contrato de `SourceReader`, `CredentialStore`, `EngineStateStore`, `DeviceConditions` y `UpdateInstaller`, que pasan los dobles.

## Fuera de alcance
- Adaptadores reales.

## Criterios de aceptación
```gherkin
Escenario: los dobles pasan las suites
  Dado los dobles de testFixtures
  Cuando se ejecutan las suites de contrato
  Entonces todas pasan

Escenario: enumerar no lee contenido
  Dado un SourceReader con un fichero cuyo contenido falla al leerse
  Cuando se enumera el origen
  Entonces la entrada aparece con tamaño y mtime sin error

Escenario: error, permiso revocado
  Dado un origen cuyo permiso se revoca en el doble
  Cuando se llama a probe
  Entonces devuelve AccessLost y enumerate no devuelve entradas

Escenario: volumen ausente
  Dado un origen en un volumen desmontado
  Cuando se llama a probe
  Entonces devuelve NotFound

Escenario: permiso denegado al guardar la credencial
  Dado un CredentialStore cuyo guardado falla
  Cuando se llama a save
  Entonces lanza un error y la credencial anterior sigue intacta

Escenario: comprobación final de un borrado
  Dado un fichero que reaparece entre la enumeración y confirmMissing
  Cuando se llama a confirmMissing
  Entonces responde Present

Escenario: error, volumen desmontado al comprobar
  Dado un fichero de la línea base y su volumen desmontado después de enumerar
  Cuando se llama a confirmMissing
  Entonces responde Unknown y nunca Missing

Escenario: borrado confirmado
  Dado la raíz con la misma identidad, el permiso concedido y la carpeta padre sin el nombre
  Cuando se llama a confirmMissing
  Entonces responde Missing
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Contrato | Suites abstractas contra los dobles (JVM) |

## Notas de diseño
- Las suites se publican en `testFixtures` para que el plugin las herede con Robolectric o en el emulador.
- Firmas: decisión local de app-android.md §2.3.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
