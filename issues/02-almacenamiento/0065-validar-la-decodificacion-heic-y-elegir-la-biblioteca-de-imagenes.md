---
id: 0065
titulo: Spike: validar la decodificación HEIC y elegir la biblioteca de imágenes para las miniaturas
epica: E2 Almacenamiento
tipo: spike
tamaño: S
adrs: [ADR-0003, ADR-0017]
depende_de: []
estado: pendiente
---

## Contexto
Decisión del usuario: miniaturas solo de imágenes (Q5), con HEIC validado en un spike pequeño dentro de E2; si no hay decodificador viable, queda como pregunta abierta. La arquitectura §5.5b menciona ImageSharp, que no está en el stack de ADR-0003 y tiene licencia propia; HEIC requiere una biblioteca nativa. Ver [storage.md §6.10](../../docs/modules/storage.md#610-miniaturas) y [Q41](../../docs/research/04-handoff-especificador.md#preguntas-abiertas).

## Alcance
- Evaluar en un contenedor Linux como el del servidor: ImageSharp (JPEG, PNG, WebP), SkiaSharp y Magick.NET (incluido HEIC), y libheif por enlace nativo si hace falta.
- Criterios: licencia (compatibilidad con el proyecto y con la distribución en Docker), tamaño añadido a la imagen, RAM y tiempo por imagen de 12 MP y 48 MP, calidad del WebP, orientación EXIF, soporte de HEIC (incluidas imágenes de iPhone con varias imágenes y HDR), avisos de seguridad recientes.
- Muestras: generadas en el contenedor (p. ej. `heif-enc` de libheif) o con licencia libre; ninguna foto personal en el repositorio.
- Resultado en `docs/research/06-spike-heic-miniaturas.md` con la tabla y una propuesta. Si la propuesta añade una dependencia, queda pendiente de la aprobación del usuario (Q41) antes de 0066.

## Fuera de alcance
- Implementar el adaptador (0066). Miniaturas de vídeo y documentos (fuera del MVP).

## Criterios de aceptación
```gherkin
Escenario: comparativa completa
  Dado las bibliotecas candidatas en un contenedor Linux
  Cuando se procesan las muestras JPEG, PNG, WebP y HEIC
  Entonces el documento recoge licencia, tamaño, RAM, tiempo y calidad por biblioteca y formato

Escenario: HEIC viable
  Dado una biblioteca que decodifica las muestras HEIC con licencia compatible
  Cuando se redacta la conclusión
  Entonces se propone esa biblioteca y 0066 incluye HEIC

Escenario: spike fallido o inconcluyente (sin decodificador HEIC viable)
  Dado que ninguna candidata decodifica HEIC con licencia y peso aceptables
  Cuando se redacta la conclusión
  Entonces HEIC queda Unsupported en 0066, Q41 sigue abierta con las opciones medidas y el resto de formatos sigue adelante

Escenario: biblioteca descartada por seguridad
  Dado una candidata con vulnerabilidades sin parchear en su decodificador
  Cuando se evalúa
  Entonces queda descartada con la referencia del aviso
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Integración | Prototipo de `IThumbnailGenerator` por biblioteca sobre las muestras, en contenedor (fuera de la CI) |

## Notas de diseño
- No se añade ninguna dependencia al repositorio en este issue: el prototipo vive en `spikes/s6-heic/`.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
