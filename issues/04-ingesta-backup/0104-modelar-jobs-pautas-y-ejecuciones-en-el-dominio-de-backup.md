---
id: 0104
titulo: Modelar Jobs, pautas, orígenes y Ejecuciones en el dominio de Backup
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0002, ADR-0010, ADR-0011, ADR-0031, ADR-0013]
depende_de: []
estado: pendiente
---

## Contexto
Primer issue del módulo Backup: el dominio puro, sin persistencia ni HTTP. Decisiones del usuario: el Job guarda la pauta (intervalo o cron simple, más «solo Wi-Fi» y «solo cargando») y el agente la ejecuta; cada origen tiene un nombre que es una carpeta bajo el `DeviceRoot`; estados de la Ejecución `Planning`, `Uploading`, `Completed`, `CompletedWithErrors`, `Failed`, `Cancelled` y `Abandoned`. Ver [backup.md §2.2](../../docs/modules/backup.md#22-reglas-de-los-jobs), [§2.3](../../docs/modules/backup.md#23-estados-de-la-ejecución) y [§2.4](../../docs/modules/backup.md#24-plan-lotes-y-entradas).

## Alcance
- `BackupJob` y `JobSource` con sus reglas: de 1 a `MaxSourcesPerJob` orígenes con nombre único (normalizado) en el Job; `DeleteMode{Keep|Propagate}`; activar y desactivar; «ejecutar ahora» (`RunRequestedAt`); `Revision` que sube en cada cambio; solo el propietario del Dispositivo lo modifica (`NotOwner`).
- `Schedule`: `Interval` (entre `MinIntervalMinutes` y 30 días) o `Cron` simple de 5 campos (`*`, números, listas, rangos y pasos; sin `L`, `W`, `#` ni segundos), `TimeZoneId` IANA obligatorio, `WifiOnly`, `ChargingOnly`. Analizador propio, sin dependencias. Cálculo del **intervalo nominal** (para el intervalo, el propio; para un cron, el mayor hueco entre disparos consecutivos en los próximos 14 días) y rechazo de crons con disparos a menos de `MinIntervalMinutes`.
- `JobFilters`: `include`/`exclude` (hasta 50 patrones glob de hasta 256 caracteres con `*`, `**`, `?`), `maxFileSizeBytes`, `excludeHidden`; solo validación de sintaxis.
- `BackupRun` con su máquina de estados y `PlanPhase{Open|Closing|Linking|Done}`: transiciones válidas de backup.md §2.3 e inválidas rechazadas; instantánea de `Revision` y `DeleteMode` al abrir.
- `RelativePathKey`: estructura de la ruta (sin segmentos vacíos, ≤ `PathMaxChars`, ≤ `PathMaxSegments`) y clave normalizada a partir de los nombres ya normalizados por Storage (`ValidateName`, 0103, en la capa de aplicación).
- `MassDeletionPolicy`: decide si un conjunto de borrados es masivo: más de `MassDeletionMaxFiles` (100) ficheros en la Ejecución, o más del `MassDeletionMaxPercent` (20 %) de algún origen que tenga al menos `MassDeletionMinSourceFiles` (50) `File` activos (decisión del usuario en [Q75](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta; las tres cifras son configurables).

## Fuera de alcance
- Persistencia (0106). Casos de uso y API (0109 y siguientes).

## Criterios de aceptación
```gherkin
Escenario: pauta por intervalo
  Dado una pauta Interval de 60 minutos con WifiOnly
  Cuando se valida
  Entonces es válida y su intervalo nominal es 60 minutos

Escenario: cron simple
  Dado el cron "0 */6 * * *" en Europe/Madrid
  Cuando se valida
  Entonces es válido y su intervalo nominal es 6 horas

Escenario: error, cron demasiado frecuente o no admitido
  Dado los crons "*/5 * * * *" y "0 0 L * *"
  Cuando se validan
  Entonces ambos se rechazan con invalid_schedule

Escenario: error, orígenes con el mismo nombre normalizado
  Dado un Job con los orígenes "Fotos" y "FOTOS"
  Cuando se valida
  Entonces se rechaza con source_name_taken

Escenario: transición inválida de una Ejecución
  Dado una Ejecución en Planning con PlanPhase Open
  Cuando se intenta completar
  Entonces el dominio devuelve PlanNotFinished y el estado no cambia

Escenario: estados terminales
  Dado una Ejecución Abandoned
  Cuando se intenta pasar a Uploading o a Completed
  Entonces el dominio lo rechaza

Escenario: ruta con segmento vacío
  Dado la ruta "2026//a.jpg"
  Cuando se construye RelativePathKey
  Entonces se rechaza con invalid_path

Esquema del escenario: umbral de borrado masivo (Q75)
  Dado <orígenes> y <borrados> borrados en la Ejecución
  Cuando se evalúa MassDeletionPolicy con 100 ficheros, 20 % y un mínimo de 50 ficheros por origen
  Entonces el conjunto <resultado>

  Ejemplos:
    | orígenes                                  | borrados           | resultado    |
    | un origen con 200 File activos            | 60 (30 %)          | es masivo    |
    | un origen con 10 File activos             | 5 (50 %)           | no es masivo |
    | tres orígenes de 40 File activos cada uno | 101 entre los tres | es masivo    |

Escenario: permiso denegado, solo el propietario modifica el Job
  Dado un Job del Dispositivo de "lucia"
  Cuando el dominio recibe un cambio con actor "pablo"
  Entonces devuelve NotOwner y la Revision no cambia
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Tablas de casos de pautas, filtros, orígenes y rutas; **propiedad** del intervalo nominal del cron (nunca menor que el hueco mínimo real entre disparos); propiedad de la máquina de estados (desde un estado terminal no se sale); `MassDeletionPolicy` en los bordes (100 y 101 ficheros, 20 % y 20,1 %, orígenes de 49 y 50 ficheros) |

## Notas de diseño
- Analizador de cron propio para no añadir dependencias (decisión local, backup.md §2.2). La zona horaria la aplica el agente; el servidor solo la usa para el atraso.
- La normalización de cada segmento la hace Storage (`ValidateName`); el dominio de Backup solo compone la clave, para que no haya dos implementaciones de las reglas de nombres.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
