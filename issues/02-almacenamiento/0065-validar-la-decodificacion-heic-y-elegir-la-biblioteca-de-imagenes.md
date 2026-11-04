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
Decisión del usuario: miniaturas solo de imágenes (Q5), con HEIC validado en un spike pequeño dentro de E2; si no hay decodificador viable, HEIC queda `Unsupported` (icono genérico). Decisión del usuario en [Q41](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) (resuelta): **SkiaSharp** (MIT) para JPEG, PNG y WebP; **Magick.NET** para HEIC **solo si este spike lo valida**, revisando aquí su licencia y el tamaño que añade a la imagen. No se evalúan otras bibliotecas para JPEG, PNG y WebP (la arquitectura §5.5b ya refleja la decisión). Ver [storage.md §6.10](../../docs/modules/storage.md#610-miniaturas).

## Alcance
- En un contenedor Linux como el del servidor: confirmar SkiaSharp (con `SkiaSharp.NativeAssets.Linux`) para JPEG, PNG y WebP, y evaluar Magick.NET para HEIC (licencia y tamaño incluidos).
- Criterios: licencia (compatibilidad con el proyecto y con la distribución en Docker), tamaño añadido a la imagen, RAM y tiempo por imagen de 12 MP y 48 MP, calidad del WebP, orientación EXIF, soporte de HEIC (incluidas imágenes de iPhone con varias imágenes y HDR), avisos de seguridad recientes.
- Muestras: generadas en el contenedor (p. ej. `heif-enc` de libheif) o con licencia libre; ninguna foto personal en el repositorio.
- Resultado en `docs/research/06-spike-heic-miniaturas.md` con la tabla y una propuesta. SkiaSharp ya está aprobada; Magick.NET solo se incorpora a 0066 si el spike la valida.

## Fuera de alcance
- Implementar el adaptador (0066). Miniaturas de vídeo y documentos (fuera del MVP).

## Criterios de aceptación
```gherkin
Escenario: comparativa completa
  Dado las bibliotecas candidatas en un contenedor Linux
  Cuando se procesan las muestras JPEG, PNG, WebP y HEIC
  Entonces el documento recoge licencia, tamaño, RAM, tiempo y calidad por biblioteca y formato

Escenario: HEIC viable
  Dado que Magick.NET decodifica las muestras HEIC con licencia compatible y un tamaño añadido aceptable
  Cuando se redacta la conclusión
  Entonces se valida Magick.NET solo para HEIC y 0066 incluye HEIC

Escenario: spike fallido o inconcluyente (sin decodificador HEIC viable)
  Dado que Magick.NET no decodifica HEIC con licencia y peso aceptables
  Cuando se redacta la conclusión
  Entonces HEIC queda Unsupported en 0066 (icono genérico), se documentan las opciones medidas y JPEG, PNG y WebP siguen adelante con SkiaSharp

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
