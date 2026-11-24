---
id: 0196
titulo: Escanear los orígenes con filtros, prefiltro por tamaño y mtime y SHA-256 en streaming
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0013, ADR-0031]
depende_de: [0191, 0192]
estado: pendiente
---

## Contexto
ADR-0013 y decisión del usuario para E6: escaneo de los orígenes como fuente de verdad, prefiltro (tamaño, `mtime`) contra el índice y SHA-256 en streaming de los candidatos; filtros del Job; ficheros bloqueados y ficheros que cambian. Ver [agente-pc.md §4.2–§4.6 y §4.10](../../docs/modules/agente-pc.md#42-escaneo).

## Alcance
- `ScanEngine` en `Core` (el nombre que usan agente-pc.md y 0237; antes `SourceScanner`): recorrido sin seguir enlaces ni puntos de montaje, directorios incompletos, escaneo completo o no, `FsEntry` por fichero.
- `JobFilterMatcher` en `Core` (`Backup/Filters/`) sobre **`Microsoft.Extensions.FileSystemGlobbing`** (decisión del usuario, [Q94](../../docs/research/04-handoff-especificador.md#preguntas-abiertas); [agente-pc.md §4.3](../../docs/modules/agente-pc.md#43-filtros)): `*` y `**` con `Matcher`; `?` con la comparación propia por segmentos del envoltorio (la biblioteca lo trata como literal); `Matcher(StringComparison.OrdinalIgnoreCase)` en Windows y `Ordinal` en Linux, nunca el valor por defecto; sin `include`, `**/*`; `exclude` gana; solo las sobrecargas `Match` en memoria con una raíz fija (ni `Execute` ni `DirectoryInfoWrapper`); `[ ] { } !` literales; en Linux, rutas con `\` solo con la comparación propia; un `exclude` que casa con una carpeta excluye su subárbol y `ScanEngine` no desciende en ella (`IsDirectoryExcluded`). `include`, `exclude`, `maxFileSizeBytes` y `excludeHidden`; filtros del origen en lugar de los del Job.
- **Fixture compartido con E7**: la tabla de casos de filtros vive en `tests/Fixtures/job-filters/cases.json` (con la columna de mayúsculas por plataforma: `windows`, `linux` y `android`), la crea este issue y la lee la suite de `JobFilterMatcher`; 0237 (E7) la lee desde Kotlin y solo añade filas de `android` (auditoría de coherencia, 2026-11-24).
- Referencia a `Microsoft.Extensions.FileSystemGlobbing` en `Directory.Packages.props` y en `Agent.Pc.Core`, con la regla de §2.2 que la limita al espacio de nombres del envoltorio.
- Prefiltro por igualdad de `Size`, `MTimeUtc` e identidad de fichero contra `IndexEntry` `Confirmed`; la identidad solo cuenta si `VolumeInfo.FileIdentityStable` (revisión del PR #14, B1).
- **Exclusión fija** en `ScanEngine` (revisión del PR #14, B3), sin incidencia y sin que los filtros la cambien: las carpetas de estado, configuración, credencial, logs y binarios del agente (`IProcessEnvironment.Paths`) y los temporales de la restauración `.dc-restore-*.tmp` (N10).
- `Hasher`: SHA-256 en streaming con `IncrementalHash`, `stat` posterior y relectura hasta `HashRereadAttempts`; `client_file_changing` si sigue cambiando.
- Conversión a rutas del protocolo (§4.5) y producción de las incidencias `client_*` de §4.10 que le tocan (`client_unreadable`, `client_file_locked`, `client_symlink_skipped`, `client_cloud_placeholder_skipped`, `client_invalid_name`, `client_path_too_long`, `client_too_large`).

## Fuera de alcance
- Borrados y sondas de la raíz (0197). Envío al servidor (0198).

## Criterios de aceptación
```gherkin
Escenario: solo lo cambiado es candidato
  Dado un índice con a.txt y b.txt confirmados y un origen donde b.txt cambió de mtime y hay un c.txt nuevo
  Cuando se escanea el origen
  Entonces los candidatos son b.txt y c.txt con su SHA-256, y a.txt no se lee

Escenario: mtime hacia atrás también es un cambio
  Dado a.txt confirmado con mtime del día 5
  Cuando su mtime pasa a ser el del día 3 con el mismo tamaño
  Entonces a.txt es candidato

Escenario: el agente no se copia a sí mismo (B3)
  Dado un Job con el origen "Casa" = la carpeta personal del usuario, que contiene la carpeta de estado, la credencial y los logs del agente, e include ["**"]
  Cuando se escanea
  Entonces ninguno de esos ficheros es candidato, no hay incidencias por ellos y nunca cuentan como borrado

Escenario: temporal de una restauración en curso (N10)
  Dado un fichero ".dc-restore-a1b2.tmp" dentro de un origen
  Cuando se escanea
  Entonces no es candidato

Escenario: memoria USB vfat vuelta a montar (B1)
  Dado un origen en una memoria vfat con 5000 ficheros confirmados, desmontada y vuelta a montar (inodos nuevos)
  Cuando se escanea
  Entonces ningún fichero se vuelve a leer: el prefiltro ignora la identidad porque FileIdentityStable es false

Escenario: filtros
  Dado include ["**/*.jpg"], exclude ["tmp/**"] y excludeHidden
  Cuando se escanea un origen con foto.jpg, tmp/x.jpg, .oculta.jpg y nota.txt
  Entonces solo foto.jpg es candidato y ninguno de los excluidos genera incidencia

Escenario: "?" casa con un solo carácter (Q94)
  Dado include ["IMG_????.jpg"]
  Cuando se escanea un origen con IMG_0001.jpg, IMG_01.jpg e IMG_00001.jpg
  Entonces solo IMG_0001.jpg es candidato, aunque la biblioteca de glob trate "?" como literal

Escenario: mayúsculas según la plataforma (Q94)
  Dado include ["**/*.jpg"]
  Cuando se escanea un origen con FOTO.JPG
  Entonces en Windows es candidato y en Linux no

Escenario: exclude de una carpeta excluye su contenido sin recorrerlo
  Dado exclude ["node_modules"] y un origen con node_modules/a/b.js y src/c.js
  Cuando se escanea
  Entonces solo src/c.js es candidato, node_modules/ no se lista, el escaneo sigue siendo completo y las entradas del índice que colgaban de node_modules/ se olvidan sin borrado

Escenario: error, fichero que cambia mientras se calcula el hash
  Dado un fichero que el fake del sistema de ficheros modifica en cada lectura
  Cuando se calcula su hash
  Entonces se intenta 3 veces y se anota client_file_changing sin enviarlo

Escenario: permiso denegado en una carpeta
  Dado la carpeta privada/ del origen sin permiso de lectura
  Cuando se escanea
  Entonces se anota client_unreadable con "privada", el escaneo no es completo y privada/ queda marcada como incompleta

Escenario: fichero bloqueado
  Dado un fichero bloqueado por otro proceso
  Cuando se escanea
  Entonces se anota client_file_locked para ese fichero y sigue con los demás
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | `JobFilterMatcher` (tabla de patrones en ambos modos de mayúsculas: `*`, `**` con cero y varios segmentos, `?`, literales `[ ] { } !`, carpeta excluida, `include` vacío, `exclude` gana, nombre de Linux con `\`; la misma tabla se ejecuta en Linux y, cuando exista el job de 0213, también en el runner de Windows), prefiltro, relectura, incidencias, con los fakes de 0191 |
| Arquitectura | `Microsoft.Extensions.FileSystemGlobbing` solo en `Agent.Pc.Core` y solo en `Backup.Filters`; sin `Matcher.Execute` ni `DirectoryInfoWrapper` |
| Integración | Escaneo de un árbol real de 10 000 ficheros en un directorio temporal: tiempo sin lecturas cuando nada cambió |

## Notas de diseño
- `HashParallelism` 1 por defecto (propuesta local): el agente va en baja prioridad y no compite por el disco.
- Q94 (2026-11-09) cambia lo aplicado: antes el *matcher* era propio y sin dependencias. La biblioteca no cubre `?` ni garantiza los nombres de Linux con `\`, de ahí el envoltorio con su comparación propia (decisión local, agente-pc.md §4.3). Si una versión futura de la biblioteca admitiera `?`, el envoltorio puede dejar de separar esos patrones sin cambiar la tabla de casos.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
