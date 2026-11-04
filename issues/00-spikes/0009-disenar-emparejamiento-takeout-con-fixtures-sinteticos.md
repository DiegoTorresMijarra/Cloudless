---
id: 0009
titulo: Diseñar el algoritmo de emparejamiento de Google Takeout con fixtures sintéticos multi-ZIP
epica: Spikes previos (S5 Takeout)
tipo: spike
tamaño: M
adrs: [ADR-0016, ADR-0004]
depende_de: []
estado: pendiente
---

## Contexto
ADR-0016: el importador de Takeout empareja cada foto con su JSON aunque estén en ZIPs distintos y restaura fecha, ubicación y álbumes. El spike busca el algoritmo y sus casos límite. Esta parte usa fixtures sintéticos y se ejecuta en la nube; el Takeout real lo aporta el usuario (issue 0010).

## Alcance (se ejecuta en la nube)
- Generador de fixtures en `spikes/s5-takeout/` que reproduce un Takeout multi-ZIP: JSON `*.supplemental-metadata.json` y variantes antiguas `*.json`, nombres truncados a 46 caracteres, duplicados `(1)`, ediciones `-editado`, Live Photos (imagen + vídeo), álbumes como carpetas, ficheros sin JSON y JSON sin foto, JSON y foto en ZIPs distintos, nombres Unicode.
- Prototipo del algoritmo de emparejamiento en streaming (sin descomprimir todo a disco): índice por ZIP, reglas de emparejamiento por prioridad, política para ambigüedades.
- Medir memoria y tiempo con ZIPs grandes sintéticos (varios GB, sin descomprimir a disco).
- Documento `docs/research/08-spike-s5-takeout.md` con el algoritmo, las reglas y los casos límite cubiertos.

## Fuera de alcance
- Adaptador de producción `Import.Takeout` e `IImportSource` (post-MVP).
- Takeout real (issue 0010).

## Criterios de aceptación
```gherkin
Escenario: foto y JSON en el mismo ZIP
  Dado un ZIP con IMG_0001.jpg y su JSON
  Cuando se ejecuta el emparejamiento
  Entonces se emite un elemento con fecha de captura, ubicación y álbum del JSON

Escenario: foto y JSON en ZIPs distintos
  Dado la foto en el ZIP 1 y su JSON en el ZIP 2
  Cuando se procesan ambos ZIPs en cualquier orden
  Entonces se obtiene el mismo emparejamiento

Escenario: casos límite con nombre truncado, duplicado o editado
  Dado ficheros con nombres truncados a 46 caracteres, sufijo (1) o -editado
  Cuando se empareja
  Entonces cada foto se asocia al JSON correcto, o se marca "ambiguo" sin elegir al azar

Escenario: foto sin JSON o JSON huérfano
  Dado un fichero sin metadatos o un JSON sin foto
  Cuando termina el proceso
  Entonces la foto se importa con la fecha del fichero/EXIF y se informa, y el JSON huérfano se lista en el informe

Escenario: spike fallido o inconcluyente
  Dado que los fixtures sintéticos no reproducen los casos reales conocidos o el algoritmo supera el presupuesto de memoria
  Cuando se redacta la conclusión
  Entonces se documentan las lagunas y pasan a verificarse con el Takeout real (0010); el resultado no se declara definitivo
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Reglas de emparejamiento sobre listados de nombres (sin I/O) |
| Integración | Pipeline en streaming sobre ZIPs sintéticos, incluida la comprobación de memoria acotada |

## Notas de diseño
- Los formatos de Takeout cambian: fijar la fecha de observación en el documento.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
