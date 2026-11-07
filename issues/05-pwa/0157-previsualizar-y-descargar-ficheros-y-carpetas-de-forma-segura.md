---
id: 0157
titulo: Previsualizar y descargar ficheros y carpetas de forma segura
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0027, ADR-0007, ADR-0019]
depende_de: [0141, 0142, 0154]
estado: pendiente
---

## Contexto
Decisión del usuario: vista previa de imagen (miniaturas de E2 y galería), vídeo y audio con los reproductores del navegador y `Range`, PDF con el visor del navegador; lo demás se descarga; el contenido de usuario se sirve de forma segura; descarga de carpetas en ZIP con límite y, para más, el export. Ver [pwa.md §7](../../docs/modules/pwa.md#7-vista-previa-y-descargas-seguras).

## Alcance
- Panel de vista previa sobre el explorador según la tabla de pwa.md §7: imagen con la miniatura M y galería entre las imágenes cargadas de la carpeta (flechas y deslizar), vídeo y audio con ticket `inline`, PDF en pestaña nueva con `noopener`, el resto con «Descargar».
- Descarga de un fichero con ticket `attachment` (de un solo uso, pedido justo antes de navegar, decisión del usuario D3) y enlace oculto con `download`.
- Vista previa con ticket `inline` (como mucho 1 h, D3): ante `404 content_ticket_invalid`, nueva petición de ticket una vez y, en vídeo y audio, vuelta a la misma posición.
- Diálogo para `413 zip_scan_limit_exceeded` (N3).
- «Descargar como ZIP» de una carpeta con `POST /api/nodes/{id}/zip-tickets`; diálogo para `413 zip_too_large` con los límites y la sugerencia del export; mensaje para `429 too_many_zip_downloads`.
- Garantías de pwa.md §7: ningún objeto local de contenido de usuario salvo la miniatura WebP, ningún `iframe` sin `sandbox`, ningún HTML de usuario en el DOM.

## Fuera de alcance
- Versiones anteriores (0160). Miniaturas de vídeo y documentos (fuera del MVP).

## Criterios de aceptación
```gherkin
Escenario: galería de imágenes
  Dado "lucia" en una carpeta con 3 JPEG y un PDF
  Cuando abre la primera imagen y pulsa "siguiente" dos veces
  Entonces ve las tres imágenes en tamaño M, el PDF no entra en la galería y axe no informa de infracciones serious ni critical en el panel

Escenario: reproducir un vídeo con saltos
  Dado un MP4 de 50 MB
  Cuando "lucia" lo abre y salta a la mitad
  Entonces el vídeo se reproduce y el navegador hace peticiones Range a /api/content/{ticket}

Escenario: un HTML subido no se ejecuta
  Dado un fichero "pagina.html" con un script que cambia el título de la página
  Cuando "lucia" lo abre desde el explorador
  Entonces no hay vista previa, solo "Descargar"; al descargarlo el título de la PWA no cambia y no aparece ningún diálogo del script

Escenario: error, carpeta demasiado grande para ZIP
  Dado Storage:Zip:MaxFiles = 100 y una carpeta con 150 ficheros
  Cuando "lucia" pulsa "Descargar como ZIP"
  Entonces ve el diálogo con "al menos 101 ficheros", el máximo de 100 y la sugerencia del export a disco

Escenario: descarga de una carpeta en ZIP
  Dado una carpeta con 3 ficheros
  Cuando "lucia" pulsa "Descargar como ZIP"
  Entonces Playwright recibe una descarga "{carpeta}.zip" que contiene los 3 ficheros

Escenario: permiso denegado, vista previa de algo compartido y retirado
  Dado "pablo" con un vídeo compartido abierto en la vista previa
  Cuando "lucia" quita la ACE y "pablo" salta a otro punto del vídeo
  Entonces el reproductor falla y la PWA muestra "No existe o no tienes acceso"

Escenario: ticket caducado
  Dado una vista previa de audio abierta y su ticket caducado por inactividad
  Cuando "lucia" pulsa reproducir
  Entonces la PWA pide otro ticket sin mostrar ningún error y el audio suena

Escenario: vídeo de más de 1 h
  Dado un vídeo reproduciéndose con un ticket inline que llega a su vida máxima de 1 h (reloj del servidor adelantado en el test)
  Cuando el reproductor pide el siguiente rango
  Entonces la PWA pide otro ticket y el vídeo sigue desde la misma posición
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Elección de vista previa por tipo, galería, reintento de ticket |
| E2E (Playwright) | Los escenarios; descarga real y comprobación del ZIP; axe en el panel |

## Notas de diseño
- El tipo lo decide el servidor (`contentType` del ticket); la PWA no lo deduce del nombre.
- En el APK (E7) o en navegadores sin visor de PDF, el PDF se descarga.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
