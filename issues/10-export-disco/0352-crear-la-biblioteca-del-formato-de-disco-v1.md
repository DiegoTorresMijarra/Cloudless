---
id: 0352
titulo: Crear la biblioteca compartida del formato de disco v1 con marcador y manifiesto versionado
epica: E10 Export a disco externo
tipo: feature
tamaño: M
adrs: [ADR-0019, ADR-0040, ADR-0041]
depende_de: [0099]
estado: pendiente
---

## Contexto
El disco lo escriben el servidor y el agente PC con el mismo formato. Biblioteca `src/Shared/DeviceCloud.Export.LocalDisk`. Ver [replication.md §4 y §5](../../docs/modules/replication.md#5-formato-del-disco-versión-1).

## Alcance
- Proyecto nuevo sin referencias a código de servidor ni del agente; única dependencia `Microsoft.Data.Sqlite` (regla de paquetes por proyecto de 0099).
- Estructura de carpetas (§5.1), `README.txt` fijo, lectura y escritura del marcador (§5.2: JSON estricto, ≤ 64 KiB, `formatVersion`).
- Manifiesto SQLite (§5.3): esquema v1, `journal_mode=DELETE`, `synchronous=FULL`, `quick_check` al abrir, versión mayor que la admitida → `UnsupportedFormat` sin escribir, migración de una menor con copia `manifest.sqlite.bak-<versión>`, manifiesto corrupto renombrado.
- Puerto `IExportFileSystem` (abrir carpeta sin seguir enlaces, crear temporal exclusivo, `fsync`, renombrar, listar, `stat`, espacio libre) que implementan el servidor (0355) y el agente (0380).

## Fuera de alcance
- Codificación de nombres (0353), escritura y papelera (0354).

## Criterios de aceptación
```gherkin
Escenario: manifiesto nuevo
  Dado un disco vacío
  Cuando se crea el manifiesto
  Entonces tiene manifestFormat = 1, layoutFormat = 1 y el targetId

Escenario: formato más nuevo
  Dado un manifiesto con manifestFormat = 2
  Cuando la biblioteca v1 lo abre
  Entonces devuelve UnsupportedFormat y el fichero no cambia

Escenario: manifiesto corrupto
  Dado un manifiesto que no pasa quick_check
  Cuando se abre
  Entonces se renombra a manifest.sqlite.corrupt-<fecha>, se crea uno nuevo y se indica que hay que reconstruir el estado

Escenario: error, marcador demasiado grande
  Dado un marcador de 1 MiB
  Cuando se lee
  Entonces el resultado es Invalid sin cargarlo entero en memoria

Escenario: permiso denegado, dependencia prohibida
  Dado que la biblioteca referencia un proyecto del servidor
  Cuando corren los tests de arquitectura
  Entonces fallan
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Marcador (válidos, desconocidos, mal formados), migraciones del manifiesto con una base v0 sintética |
| Arquitectura | Referencias y paquetes de la biblioteca |

## Notas de diseño
- `Microsoft.Data.Sqlite` ya está aprobado para el agente (Q94) y ADR-0019 exige `manifest.sqlite`, así que no es una dependencia nueva para el servidor (decisión del agente, en el PR).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
