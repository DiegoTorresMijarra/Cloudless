---
id: 0175
titulo: Probar la seguridad del contenido servido y de la PWA
epica: E5 PWA
tipo: test
tamaño: M
adrs: [ADR-0027, ADR-0007, ADR-0018, ADR-0017]
depende_de: [0142, 0156, 0157, 0159, 0160, 0161, 0162, 0165, 0166, 0168, 0169]
estado: pendiente
---

## Contexto
E5 abre superficies nuevas: contenido de usuario servido al navegador, nombres de ficheros y de usuarios en la interfaz, tickets en URLs, listados, búsqueda, ZIP y miniaturas que podrían revelar lo que no se puede leer, y un *service worker* que podría guardar datos. Este issue reúne las pruebas de extremo a extremo de esas amenazas ([pwa.md §12](../../docs/modules/pwa.md#12-seguridad-del-frontal), [storage.md §12.2 y §12.4](../../docs/modules/storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga)).

## Alcance
- **XSS por nombres**: ficheros, carpetas, usuarios, grupos y Jobs con nombres como `<img src=x onerror=alert(1)>`, `"><svg onload=alert(1)>` y `{{constructor.constructor('alert(1)')()}}` recorridos por todas las pantallas de E5 (explorador, migas, búsqueda, papelera, Versiones, compartir, auditoría, cuotas, salud, Jobs): ningún diálogo de `alert`, ningún error de Trusted Types, texto literal visible.
- **XSS por contenido**: HTML, SVG con script, HTML con cabecera de imagen falsa y PDF con JavaScript, abiertos por todas las vías (vista previa, descarga, URL del ticket abierta directamente en una pestaña): ninguno ejecuta script en el origen de la PWA (la página de prueba vigila `document.cookie`, `localStorage` y una variable global).
- **Cabeceras**: CSP de la PWA (con Trusted Types, `frame-ancestors 'none'`, `script-src 'self'` sin `'unsafe-inline'` ni `'unsafe-eval'`, y `'unsafe-inline'` solo en `style-src`; revisión del PR #12, N14; un script en línea inyectado en una prueba no se ejecuta) y del contenido (`sandbox`, `nosniff`, `CORP`, `Referrer-Policy`, `Cache-Control`) en las respuestas reales.
- **Tickets**: no aparecen en los logs ni en las trazas; caducan; no sirven tras revocar la Sesión ni para otro Nodo cambiando la URL.
- **Service worker**: tras navegar por todas las pantallas, sus cachés no contienen URLs de `/api`, `/uploads` ni `/connect`; tras cerrar sesión no se ven datos al volver atrás.
- **Fugas de existencia**: para un Nodo sin `read` (con hermanos legibles), su nombre no aparece en `ListChildren`, migas, búsqueda, papelera, ZIP ni `path-lookup` sin `write`, y su id responde igual que un id inexistente en `GET /api/nodes/{id}`, `…/thumbnail`, `…/content`, `…/versions` y `…/content-tickets`.

## Fuera de alcance
- Seguridad de identidad (0039) y del protocolo de backup (0133).

## Criterios de aceptación
```gherkin
Escenario: nombre con HTML en todas las pantallas
  Dado un fichero llamado "<img src=x onerror=alert(1)>.txt" en una carpeta compartida y en la papelera, con Versiones y en una búsqueda
  Cuando Playwright recorre las pantallas que lo muestran
  Entonces ningún alert se dispara y el nombre aparece como texto literal

Escenario: abrir directamente la URL de un ticket de un HTML subido
  Dado un fichero "x.html" con un script que escribe en localStorage
  Cuando se abre la URL de su ticket en una pestaña nueva del mismo navegador
  Entonces el navegador lo descarga o lo muestra aislado y localStorage de la PWA no cambia

Escenario: error, un ticket manipulado
  Dado un ticket válido de "a.pdf"
  Cuando se cambia un carácter de la URL
  Entonces responde 404 content_ticket_invalid

Escenario: permiso denegado sin revelar existencia
  Dado "pablo" sin read en "Lucía/Privado/secreto.txt" y con read en su carpeta hermana
  Cuando usa el id de "secreto.txt" en las cinco rutas de lectura y busca "secreto"
  Entonces cada ruta responde exactamente como con un id inexistente (mismo estado, mismo code, mismo cuerpo salvo traceId) y la búsqueda no lo devuelve

Escenario: el service worker no guarda datos
  Dado una sesión que ha recorrido todas las pantallas
  Cuando se inspeccionan las cachés y se cierra sesión
  Entonces no hay respuestas de la API en caché y "atrás" no muestra datos
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| E2E (Playwright) | Nombres, contenido, *service worker* y recorrido de pantallas |
| Integración | Cabeceras, tickets, logs y fugas de existencia por HTTP |

## Notas de diseño
- Si un navegador objetivo no aísla el PDF con su CSP, se documenta y se fuerza la descarga; no se relaja la CSP sin preguntar (storage.md §12.4).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
