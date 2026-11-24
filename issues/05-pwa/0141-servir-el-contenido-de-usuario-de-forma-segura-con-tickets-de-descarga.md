---
id: 0141
titulo: Servir el contenido de usuario de forma segura con tickets de descarga
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0007, ADR-0008, ADR-0018, ADR-0025]
depende_de: [0024, 0057, 0066, 0139]
estado: pendiente
---

## Contexto
Decisión del usuario: vista previa de imagen, vídeo, audio y PDF con los reproductores y el visor del navegador y `Range`; el contenido de usuario se sirve de forma que un HTML o un SVG subido no ejecute nada en el origen de la PWA. Como la PWA guarda el access token solo en memoria, el navegador necesita una URL que funcione sin `Authorization`: los **tickets de descarga** ([Q88](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-07, decisión del usuario). Ver [storage.md §12.4](../../docs/modules/storage.md#124-contenido-servido-de-forma-segura-y-tickets-de-descarga).

## Alcance
- Puerto `IContentTicketStore` con adaptador en memoria (hash SHA-256 del ticket, principal, Sesión, Nodo, Versión, disposición, tipo, creación, último uso; máximo por Sesión con descarte del más antiguo). Caducidad según la **decisión del usuario D3 (2026-11-07, revisión del PR #12)**: `attachment`, de un solo uso (lo consume el primer `GET`, no un `HEAD`) y caduca si no empieza en 60 s; `inline`, 10 min sin uso y como mucho 1 h de vida.
- Nota de despliegue: el proxy no registra la ruta ni la *query* de `/api/content/*` ([deploy/README.md](../../deploy/README.md#proxy-inverso-y-tickets-de-descarga)); la configuración de Caddy la deja 0012.
- `POST /api/nodes/{id}/content-tickets` (solo Sesión `Pwa`; `read` o `history` con la regla del `404` de 0139).
- `GET` y `HEAD /api/content/{ticket}`: búsqueda en tiempo constante, `IIdentityQueries.IsSessionActiveAsync` (aditivo en Identity, [identity.md §12.2](../../docs/modules/identity.md#122-consulta-de-sesión-activa); lo añade este issue) y nueva autorización en **cada** petición; `Range`, `If-Range`, `ETag`.
- Detección del tipo por los primeros bytes del Blob y lista blanca de tipos `inline`; el resto `application/octet-stream` con `attachment`.
- Cabeceras de seguridad (storage.md §12.4) también en `GET /api/nodes/{id}/content` y en las miniaturas; `Content-Disposition` con nombre ASCII saneado y `filename*`.
- Redacción de `/api/content/*` en logs y trazas.
- Ajustes de configuración `Storage:ContentTicket:*`.

## Fuera de alcance
- ZIP (0142). Vista previa en la PWA (0157). Pruebas de XSS de extremo a extremo (0175).

## Criterios de aceptación
```gherkin
Escenario: reproducir un vídeo con rangos
  Dado "lucia" con un MP4 de 50 MB en su Espacio
  Cuando pide un ticket inline y hace GET /api/content/{ticket} con Range: bytes=0-1048575
  Entonces responde 206 con Content-Type video/mp4, Content-Disposition inline, X-Content-Type-Options nosniff y la CSP con sandbox

Escenario: un HTML subido nunca se sirve como HTML
  Dado un fichero "foto.jpg" cuyo contenido es un documento HTML con un script
  Cuando "lucia" pide un ticket inline y lo abre
  Entonces responde application/octet-stream con Content-Disposition attachment y la CSP con sandbox

Escenario: un SVG se descarga
  Dado un fichero "logo.svg"
  Cuando se pide un ticket inline
  Entonces el ticket se emite como attachment

Escenario: nombre de fichero que intenta inyectar cabeceras
  Dado un fichero llamado "a\"; x=\"b.pdf" (con comillas y punto y coma)
  Cuando se descarga con su ticket
  Entonces Content-Disposition lleva el nombre ASCII saneado con "_" y el nombre original solo en filename* codificado, y no aparece ninguna cabecera extra

Escenario: un ticket de descarga es de un solo uso
  Dado un ticket attachment de "a.pdf"
  Cuando se hace HEAD, después GET (que descarga el fichero) y otra vez GET
  Entonces el HEAD y el primer GET responden 200 y el segundo GET 404 content_ticket_invalid

Escenario: error, ticket de descarga que no empieza a tiempo
  Dado un ticket attachment emitido hace 61 s y sin usar
  Cuando se hace GET
  Entonces responde 404 content_ticket_invalid

Escenario: error, ticket de vista previa con más de 1 h
  Dado un ticket inline usado cada pocos minutos desde hace 61 min
  Cuando el reproductor pide otro rango
  Entonces responde 404 content_ticket_invalid

Escenario: error, ticket caducado o desconocido
  Dado un ticket sin usar durante más de ContentTicket:IdleTimeout
  Cuando se pide GET /api/content/{ticket}
  Entonces responde 404 content_ticket_invalid, igual que con un ticket inventado

Escenario: revocar la Sesión corta la reproducción
  Dado una reproducción en curso con un ticket de la Sesión S
  Cuando "lucia" revoca S desde otra Sesión y el reproductor pide el siguiente rango
  Entonces responde 404 content_ticket_invalid

Escenario: permiso denegado, ACE revocada a mitad
  Dado "pablo" reproduciendo un audio compartido con él por una ACE
  Cuando "lucia" quita la ACE y el reproductor pide el siguiente rango
  Entonces responde 404 content_ticket_invalid y se audita storage.access.denied

Escenario: permiso denegado a un Token
  Dado un Token de "lucia" con read
  Cuando llama a POST /api/nodes/{id}/content-tickets
  Entonces responde 403 interactive_session_required

Escenario: el ticket no aparece en los logs
  Dado una petición GET /api/content/{ticket}
  Cuando se revisan los logs y las trazas capturados por el test
  Entonces no contienen el ticket
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Detección de tipo por los primeros bytes (tabla con JPEG, PNG, GIF, WebP, PDF, MP4, WebM, Ogg, MP3, WAV, FLAC, HTML, SVG, XML y HTML con cabecera de imagen falsa); saneado del nombre ASCII (propiedad: sin CR, LF, comillas ni `;`) |
| Aplicación | Caducidad por inactividad y absoluta; máximo por Sesión; nueva autorización en cada uso |
| Integración | Los escenarios con PostgreSQL y FileSystem; `HEAD`, `Range` válido e inválido (`416`), `If-Range` |

## Notas de diseño
- El almacén en memoria es suficiente con un único proceso (ADR-0002); un reinicio invalida los tickets y la PWA pide otro.
- El PDF inline va sin `sandbox` (algunos visores no funcionan aislados) pero con su tipo deducido de los bytes y `nosniff`; si un navegador objetivo no lo muestra, se descarga y no se relaja la CSP sin preguntar.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
