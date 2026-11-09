---
id: 0158
titulo: Subir ficheros desde la PWA con un cliente tus y una cola de subidas
epica: E5 PWA
tipo: feature
tamaño: M
adrs: [ADR-0028, ADR-0030, ADR-0012, ADR-0027]
depende_de: [0147, 0154]
estado: pendiente
---

## Contexto
Decisión del usuario: la PWA sube por **tus vía Ingest** ([ADR-0028](../../docs/adr/0028-subida-interactiva-desde-la-pwa-por-tus.md)). El cliente tus es **`tus-js-client`** detrás de la interfaz `TusUploader` (decisión del usuario en [Q85](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta, 2026-11-07; [ADR-0030](../../docs/adr/0030-cliente-tus-de-la-pwa-con-tus-js-client.md)), en lugar del cliente propio que se había aplicado de forma provisional. Este issue pone el cliente, el registro y la cola con el botón «Subir ficheros»; arrastrar, carpetas y conflictos llegan en 0159. Ver [pwa.md §5](../../docs/modules/pwa.md#5-subida).

## Alcance
- Dependencia `tus-js-client` con versión exacta en `package.json` y `package-lock.json` (aprobada por ADR-0030).
- `TusUploader` y su adaptador `TusJsClientUploader` sobre `tus-js-client` (pwa.md §5.3), el único fichero que importa la biblioteca: metadatos `uploadId`, `size` y `mtime`; `parallelUploads: 1`; `chunkSize` = `min(maxPatchBytes, 8 MiB)`; `storeFingerprintForResuming: false`; *bearer* en `onBeforeRequest`; `retryDelays` y `onShouldRetry` de pwa.md §5.3; reanudación con `HEAD`; tratamiento de `409`, `404`, `409 upload_in_progress` (con `uploadUrl` = `Location`), `401` (refresco del token), `429` y `503` (`Retry-After`), `410` y `460`.
- Cola: registro con `POST /api/uploads/interactive` por lotes (política `FailIfExists` para todos en este issue), 3 subidas a la vez como mucho (y nunca más que `maxConcurrentPatches` de `GET /api/uploads/limits`), progreso por fichero y total, pausar, reanudar y cancelar (`POST /api/uploads/{uploadId}/cancel`, `DELETE /api/uploads/interactive/{batchId}`), pausa sin conexión y reanudación al volver, aviso `beforeunload` con subidas activas.
- Resultado con `GET /api/uploads/{uploadId}` y refresco de la carpeta.
- Validación local de nombres y tamaño antes de registrar.
- Anuncio del progreso y del fin para lectores de pantalla.

## Fuera de alcance
- Arrastrar, carpetas, consulta de rutas y diálogo de conflictos (0159). Subida en segundo plano con la app cerrada (E7).

## Criterios de aceptación
```gherkin
Escenario: subir dos ficheros
  Dado "lucia" en "Docs" (con write)
  Cuando elige "a.pdf" (3 MB) y "b.jpg" (12 MB) con "Subir ficheros"
  Entonces la cola muestra el progreso de ambos, al terminar aparecen en la carpeta y el lector de pantalla anuncia "2 ficheros subidos"

Escenario: corte de red a mitad
  Dado una subida de 40 MB en curso
  Cuando Playwright corta la red durante 5 s y la restablece
  Entonces la subida se pausa con "Sin conexión", se reanuda desde el último desplazamiento confirmado y termina con el contenido íntegro (mismo SHA-256)

Escenario: cancelar
  Dado una subida en curso
  Cuando "lucia" la cancela
  Entonces desaparece de la cola y no se crea ninguna Versión

Escenario: error, cuota insuficiente
  Dado "Docs" en un Espacio al que le faltan 5 MB para la cuota
  Cuando "lucia" sube un fichero de 12 MB
  Entonces ve "No hay espacio: faltan X en el Espacio" y no se transfiere nada

Escenario: error, nombre que aparece durante la subida
  Dado "nuevo.txt" que no existía al registrarlo y que otra sesión crea antes del final
  Cuando termina la subida
  Entonces el elemento queda en "conflicto" con la opción de volver a decidir

Escenario: permiso denegado sin write
  Dado "pablo" con solo read en "Docs"
  Cuando abre "Docs"
  Entonces no ve "Subir ficheros", y si fuerza la subida con la API recibe 403 y la cola muestra "No tienes permiso para subir aquí"

Escenario: error, la subida caducó en el servidor
  Dado una subida en curso cuyo recurso tus responde 410 upload_gone
  Cuando el adaptador recibe la respuesta
  Entonces no reintenta, la cola muestra el mensaje de upload_gone sin la opción "Reintentar" y no queda nada guardado en localStorage

Escenario: accesibilidad de la cola
  Dado la cola con subidas activas
  Cuando se recorre con el teclado
  Entonces pausar y cancelar son alcanzables y axe no informa de infracciones serious ni critical
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unitarios (Vitest) | Adaptador `TusJsClientUploader` con `tus-js-client` contra un servidor tus simulado (cortes, `409`, `404`, `409 upload_in_progress`, `401` con refresco, `Retry-After`, `410`, `460`); nada guardado en `localStorage` ni en `IndexedDB` tras subir; ningún fichero fuera del adaptador importa `tus-js-client` (test que recorre el código, como el de estructura de 0152); cola (concurrencia, pausa, cancelación) |
| E2E (Playwright) | Los escenarios contra el servidor en contenedores, con corte de red simulado por Playwright |

## Notas de diseño
- `tus-js-client` está detrás de `TusUploader`: la cola no conoce la biblioteca y otra implementación se enchufaría sin tocarla (ADR-0030).
- La biblioteca usa su propia pila HTTP, no `HttpClient`: el interceptor de 0035 no la ve, por eso el adaptador pone el *bearer* en `onBeforeRequest` y trata el `401` en `onShouldRetry` (pwa.md §5.3).
- La PWA no calcula el SHA-256 ([Q93](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
