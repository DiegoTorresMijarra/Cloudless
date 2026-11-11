---
id: 0278
titulo: Crear la tool get_metadata con los metadatos del Nodo y de la Versión y el puerto de EXIF con su adaptador nulo
epica: E8 MCP
tipo: feature
tamaño: S
adrs: [ADR-0009, ADR-0007]
depende_de: [0141, 0275]
estado: pendiente
---

## Contexto
`get_metadata` devuelve lo que se sabe de un fichero sin descargarlo. El EXIF necesita una biblioteca: el usuario aprobó `MetadataExtractor` el 2026-11-11 ([Q108](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta) y el adaptador real es [0279](0279-leer-el-exif-sin-ubicacion-en-get-metadata.md); este issue deja el puerto con un adaptador nulo, que sigue sirviendo para los tests y como reserva. Ver [mcp.md §6.2](../../docs/modules/mcp.md#62-get_metadata-decisión-del-usuario) y [storage.md §14.2](../../docs/modules/storage.md#142-exif-q108).

## Alcance
- Puerto `IImageMetadataReader` (Storage.Application) y adaptador nulo (`exifStatus = "unavailable"`).
- Caso de uso `GetFileMetadata`: Nodo, Versión, tipo deducido de los bytes (detector de 0141), dimensiones con SkiaSharp (Q41) para JPEG, PNG y WebP, y EXIF del puerto sin `Location` salvo `includeLocation`.
- Tool `get_metadata(nodeId, versionId?, includeLocation?)`; `includeLocation` en `mcp.tool.called`.

## Fuera de alcance
- El adaptador de EXIF real (0279).

## Criterios de aceptación
```gherkin
Escenario: metadatos de una imagen
  Dado un Token con [read] y "Fotos/playa.jpg" de 4000×3000
  Cuando llama a get_metadata
  Entonces recibe kind, name, path, versionId, size, sha256, sourceMTime, uploadedAt, detectedType "image/jpeg", width 4000, height 3000, exif null y exifStatus "unavailable"

Escenario: fichero que no es imagen
  Dado "Docs/notas.txt"
  Cuando llama a get_metadata
  Entonces recibe los metadatos sin width, height ni exif

Escenario: tipo por los bytes
  Dado "Fotos/truco.jpg" que en realidad es HTML
  Cuando llama a get_metadata
  Entonces detectedType es "application/octet-stream"

Escenario: carpeta
  Cuando llama a get_metadata sobre una carpeta
  Entonces devuelve not_a_file

Escenario: fuera del alcance
  Cuando llama sobre un fichero fuera de su alcance
  Entonces devuelve node_not_found

Escenario: Versión anterior sin history
  Cuando pide una Versión anterior con un Token sin history
  Entonces devuelve node_action_denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | `GetFileMetadata` con fakes del lector; quita `Location` sin `includeLocation` |
| Integración | Tool con imágenes de prueba reales |

## Notas de diseño
- Las imágenes HEIC dan dimensiones solo si 0065 validó Magick.NET; si no, sin dimensiones.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
