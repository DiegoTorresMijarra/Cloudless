---
id: 0237
titulo: Escanear los orígenes del móvil con filtros, prefiltro y SHA-256 en streaming
epica: E7 App Android
tipo: feature
tamaño: M
adrs: [ADR-0010, ADR-0013, ADR-0033]
depende_de: [0227, 0232]
estado: pendiente
---

## Contexto
Motor de ADR-0013: escaneo como fuente de verdad, prefiltro por (tamaño, `mtime`) contra el índice y SHA-256 en streaming de los candidatos. Semántica de filtros de E6 ([agente-pc.md §4.3](../../docs/modules/agente-pc.md#43-filtros)) con implementación propia en Kotlin. Ver [app-android.md §6.2 y §6.3](../../docs/modules/app-android.md#62-escaneo-y-filtros).

## Alcance
- `ScanEngine` en `:engine` sobre `SourceReader`: escaneo completo de cada origen de la copia del Job, con la marca de completo o incompleto.
- `JobFilterMatcher` propio: `*`, `**`, `?`, `exclude` gana, sin `include` entra todo, `exclude` de una carpeta excluye su subárbol (y el escaneo no desciende), `include` solo casa con ficheros, `[ ] { } !` literales, sin distinguir mayúsculas en Android; `excludeHidden` (nombre que empieza por `.`) y `maxFileSizeBytes`. Los filtros de un origen sustituyen a los del Job.
- Tabla de casos en `tests/Fixtures/job-filters/cases.json` (con la columna de mayúsculas por plataforma), **creada por 0196 (E6)** y compartida: la suite Kotlin la lee tal cual y este issue solo añade filas de `android`. No se duplica la tabla. La hoja de ruta pone E6 entera antes de E7, así que el fichero ya existe al llegar aquí; no se declara `depende_de: 0196` para no arrastrar su cierre transitivo a la fase D de E7 (el prompt de E7 ya lista las fases de E6 que necesita).
- Prefiltro: `Confirmed` con el mismo tamaño y `mtime` exactos → no se lee. Hash de los candidatos con `MessageDigest` y búfer de 1 MiB, de uno en uno; si el tamaño o el `mtime` cambian tras el hash, hasta 3 intentos y después `client_file_changing`; mayor que `maxFileBytes` → `client_too_large` sin leer.
- Reglas de rutas de E4 (`client_path_too_long`, `client_invalid_name`).
- **Fuente de `size` y `mtime`** (revisión del PR #16, N6; [app-android.md §4.4](../../docs/modules/app-android.md#44-rutas-relativas-nombres-y-fechas)): la misma para el prefiltro y para la comprobación tras el hash; el tamaño del plan es el de los bytes leídos (si no coincide con el de la fuente, se repite el hash). Con `mtime` ausente o que no cambia, el fichero es siempre candidato y, cuando su hash cambia, se envía como `mtime` la fecha en que se vio el cambio, guardada en `IndexEntry.ChangeSeenAtUtc`.
- Orígenes de fichero suelto (Documento SAF y ruta directa a un fichero): una sola entrada con el nombre del fichero.

## Fuera de alcance
- Borrados y salvaguardas (0238). Envío del plan (0239).

## Criterios de aceptación
```gherkin
Escenario: incremental
  Dado 1000 ficheros confirmados en el índice y 2 cambiados
  Cuando se escanea
  Entonces solo se leen y se calcula el hash de los 2 cambiados

Escenario: filtros con ? y mayúsculas
  Dado include ["IMG_????.JPG"] en Android
  Cuando se evalúan "img_0001.jpg" e "IMG_01.JPG"
  Entonces el primero entra y el segundo no

Escenario: carpeta excluida
  Dado exclude [".thumbnails"]
  Cuando se escanea un árbol con DCIM/.thumbnails con 5000 ficheros
  Entonces el escaneo no desciende en esa carpeta y no cuenta como incompleta

Escenario: error, fichero que cambia mientras se lee
  Dado un vídeo que se sigue grabando durante el hash
  Cuando se calcula su hash 3 veces sin estabilizarse
  Entonces se omite con client_file_changing

Escenario: permiso denegado al leer un fichero
  Dado un fichero que falla con SecurityException al abrirlo
  Cuando se calcula su hash
  Entonces se anota client_unreadable y el escaneo sigue

Escenario: contenido A → B → A con mtime que no cambia
  Dado un elemento de MediaStore con DATE_MODIFIED fijo, confirmado con el hash de A
  Cuando su contenido pasa a B y en otra Ejecución vuelve a A
  Entonces cada cambio de hash se envía con la fecha en que se vio (guardada en ChangeSeenAtUtc), creciente, y el último A no queda como unchanged frente al primero

Escenario: el tamaño del plan es el leído
  Dado un fichero cuya columna SIZE dice 1000 y del que se leen 1200 bytes
  Cuando se calcula su hash
  Entonces se repite el hash y, si sigue sin coincidir, se omite con client_file_changing

Escenario: fichero demasiado grande
  Dado un fichero mayor que limits.maxFileBytes
  Cuando se escanea
  Entonces se omite con client_too_large sin leerlo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad (JVM) | Tabla JSON de filtros; prefiltro; reintentos del hash; rutas largas y nombres no válidos; con los dobles de 0227 |

## Notas de diseño
- Sin observador de cambios en E7 (app-android.md §6.2).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
