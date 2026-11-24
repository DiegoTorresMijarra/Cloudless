---
id: 0066
titulo: Generar miniaturas de imágenes en segundo plano tras el alta de Versión
epica: E2 Almacenamiento
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0003, ADR-0017]
depende_de: [0057, 0064, 0065]
estado: pendiente
---

## Contexto
Decisión del usuario: miniaturas WebP de lado máximo 256 px (S) y 1024 px (M), generadas por un trabajo asíncrono tras el alta de Versión (no bloquea la subida), icono genérico si falla. Biblioteca decidida en [Q41](../../docs/research/04-handoff-especificador.md#preguntas-abiertas): SkiaSharp para JPEG, PNG y WebP; Magick.NET para HEIC solo si el spike 0065 lo valida. Ver [storage.md §6.10](../../docs/modules/storage.md#610-miniaturas).

## Alcance
- Puerto `IThumbnailGenerator` y adaptador en `Storage.Infrastructure` con SkiaSharp (Q41) y, si 0065 valida Magick.NET, decodificación HEIC con Magick.NET.
- Tablas `Thumbnail` y `ThumbnailTask`; `IThumbnailRepository`.
- Manejador interno de `FileVersionCreated`: encola una tarea por Blob nuevo (idempotente).
- Trabajador `ProcessThumbnails` en `DeviceCloud.Jobs` (`FOR UPDATE SKIP LOCKED`): `Probe`, generación S y M (orientación EXIF, sin metadatos, sin ampliar), almacenamiento como Blobs con `StoreBlob` (reserva antes del PUT) y registro de las filas `Thumbnail` en una transacción que bloquea, en orden de hash, el **Blob de origen** y los WebP y exige que todos estén `Present` (si el origen está `Deleting` o ya no existe, descarta las miniaturas y los WebP quedan para el GC), límites `Thumbnails.MaxSourceBytes`, `Thumbnails.MaxSourcePixels` y `Thumbnails.TimeoutSeconds`, reintentos con espera hasta `MaxAttempts`.
- `GetThumbnail` (`GET /api/nodes/{id}/thumbnail?size=s|m&versionId=`): `read` para la actual, `history` para una anterior; `404 thumbnail_not_available` con `status`; `Cache-Control: private` y `ETag`.
- GC: `Thumbnail.ThumbBlobHash` cuenta como referencia en el mark; el sweep de un Blob borra sus filas `Thumbnail` y `ThumbnailTask`; el modelo de 0064 se amplía con miniaturas.

## Fuera de alcance
- HEIC si 0065 no encuentra decodificador viable. Vídeo y documentos. Pantallas (E5).

## Criterios de aceptación
```gherkin
Escenario: miniatura de un JPEG
  Dado una Versión nueva de "foto.jpg" de 4000x3000
  Cuando el trabajador procesa la tarea
  Entonces existen miniaturas WebP S (256x192) y M (1024x768), la tarea queda Ready y la subida no esperó a la generación

Escenario: deduplicación
  Dado dos Versiones con el mismo Blob
  Cuando se procesan
  Entonces se genera un único par de miniaturas

Escenario: no es una imagen
  Dado una Versión de "notas.pdf"
  Cuando el trabajador procesa la tarea
  Entonces queda Unsupported y GET /api/nodes/{id}/thumbnail responde 404 thumbnail_not_available con status unsupported

Escenario: imagen corrupta
  Dado un JPEG truncado
  Cuando se agotan los intentos
  Entonces la tarea queda Failed y la API responde 404 thumbnail_not_available con status failed

Escenario: bomba de descompresión
  Dado una imagen PNG de 30000x30000 píxeles
  Cuando se procesa
  Entonces se rechaza por MaxSourcePixels sin agotar la memoria y queda Failed

Escenario: permiso denegado
  Dado "pablo" sin relación con el Espacio
  Cuando pide la miniatura de "foto.jpg"
  Entonces responde 403 node_action_denied y se audita storage.access.denied

Escenario: GC de miniaturas
  Dado "foto.jpg" purgado y su Blob borrado por el GC
  Cuando se ejecuta CollectGarbage pasada la gracia otra vez
  Entonces las filas de miniatura desaparecen y sus Blobs WebP también

Escenario: el GC nunca borra una miniatura en uso
  Dado el modelo de propiedades de 0064 ampliado con generación de miniaturas
  Cuando se ejecuta
  Entonces ninguna fila Thumbnail apunta a un Blob ausente del motor

Escenario: el origen se borra mientras se generan las miniaturas
  Dado una tarea en curso para el Blob X y el sweep que pone X en Deleting antes del registro (forzado desde el harness)
  Cuando el trabajador intenta registrar las miniaturas
  Entonces no se crea ninguna fila Thumbnail y los WebP quedan huérfanos para el GC

# Pendiente de diseño (storage.md §6.14, N7): reclamación de miniaturas abierta durante la generación. Antes de cerrar el issue, un test reproduce el escenario de fallo y pasa con la solución elegida.
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Encolado idempotente, estados, reintentos, permisos de `GetThumbnail` |
| Contrato | El adaptador de `IThumbnailGenerator` pasa una suite pequeña de formatos (JPEG, PNG, WebP y HEIC si aplica), orientación y límites |
| Integración | Trabajador con PostgreSQL + FileSystem; endpoint; GC con miniaturas; propiedades de 0064 ampliadas |

## Notas de diseño
- Adaptador dentro de `Storage.Infrastructure`, sin proyecto nuevo (decisión local).
- Las miniaturas no cuentan para la cuota (storage.md §2.6).
- **Pendiente de diseño**: N7 de [storage.md §6.14](../../docs/modules/storage.md#614-riesgos-de-concurrencia-detectados-en-revisión-pendientes-de-resolver-en-la-implementación); resolver al implementar, sin cambiar el contrato.
- **Nota de cambio (E5, [Q90](../../docs/research/04-handoff-especificador.md#preguntas-abiertas), resuelta el 2026-11-07; propagada en la auditoría de coherencia del 2026-11-24)**: el escenario «permiso denegado» (la miniatura, para quien no tiene relación con el Espacio) pasa a `404 node_not_found`. Quien tiene `read` y no `history` pidiendo la miniatura de una Versión anterior sigue en `403 node_action_denied`. Lo actualiza el issue [0139](../05-pwa/0139-filtrar-listados-y-recortar-migas-por-permiso-de-lectura.md) en el mismo PR de E5; hasta entonces este issue conserva el `403` de su etapa. Con `read`, el `403` no cambia.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
