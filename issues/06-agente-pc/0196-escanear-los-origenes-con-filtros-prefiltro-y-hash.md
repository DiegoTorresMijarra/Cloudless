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
- `SourceScanner` en `Core`: recorrido sin seguir enlaces ni puntos de montaje, directorios incompletos, escaneo completo o no, `FsEntry` por fichero.
- `FilterMatcher` propio (`*`, `**`, `?`; `include`, `exclude`, `maxFileSizeBytes`, `excludeHidden`; filtros del origen en lugar de los del Job; mayúsculas según la plataforma).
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
| Unidad | `FilterMatcher` (tabla de patrones en ambos modos de mayúsculas), prefiltro, relectura, incidencias, con los fakes de 0191 |
| Integración | Escaneo de un árbol real de 10 000 ficheros en un directorio temporal: tiempo sin lecturas cuando nada cambió |

## Notas de diseño
- `HashParallelism` 1 por defecto (propuesta local): el agente va en baja prioridad y no compite por el disco.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
