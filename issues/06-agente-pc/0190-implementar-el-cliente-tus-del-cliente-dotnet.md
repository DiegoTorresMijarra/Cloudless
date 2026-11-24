---
id: 0190
titulo: Implementar el cliente tus de DeviceCloud.Client con reanudación, límite de ancho de banda y finalización
epica: E6 Agente PC
tipo: feature
tamaño: M
adrs: [ADR-0012, ADR-0031]
depende_de: [0115, 0117, 0187]
estado: pendiente
---

## Contexto
ADR-0031 (que sustituye a ADR-0011): `DeviceCloud.Client` incluye el cliente tus. Propuesta aplicada en [Q95](../../docs/research/04-handoff-especificador.md#preguntas-abiertas) y confirmada por el usuario el 2026-11-09: implementación propia sobre `HttpClient`, sin dependencias. Ver [cliente-dotnet.md §5](../../docs/modules/cliente-dotnet.md#5-cliente-tus) y [ingest.md §7.1](../../docs/modules/ingest.md#71-tus-uploads).

## Alcance
- `ITusUploader` con `IUploadSource` (lectura por desplazamiento) e `IBandwidthLimiter`: creación con los cinco de ADR-0012 más `uploadId` ([ADR-0047](../../docs/adr/0047-flujo-de-subida-de-e4-con-pasos-idempotentes-replan-y-uploadid.md)), `PATCH` por trozos, `HEAD` y reanudación, recurso caducado (`404`) recreado con el mismo `uploadId`, `409 upload_in_progress` con `Location`, `410`, `460 hash_mismatch`, `503` con `finalize` tras `Retry-After`, respuesta perdida del último `PATCH` (`GET` del estado y `finalize`), `PATCH` sin progreso durante 60 s.
- Ejecutar la suite `TusServerContract` de E4 (0115) con este cliente.

## Fuera de alcance
- Cuántas subidas a la vez y qué hacer con un `460` (0199).

## Criterios de aceptación
```gherkin
Escenario: subida por trozos con un corte
  Dado una subida Ready de 100 MiB y MaxPatchBytes 64 MiB en el servidor en proceso
  Cuando el cliente sube con trozos de 32 MiB y el proxy de pruebas corta la conexión en el segundo
  Entonces el cliente hace HEAD, continúa desde Upload-Offset y termina con created

Escenario: límite de ancho de banda
  Dado un IBandwidthLimiter de 1 MiB/s con un TimeProvider de pruebas
  Cuando sube 5 MiB
  Entonces el envío no dura menos de 4 s simulados

Escenario: recurso caducado
  Dado un recurso tus que el servidor ya caducó (404)
  Cuando el cliente intenta reanudar
  Entonces crea otro recurso con el mismo uploadId y empieza desde 0

Escenario: error, hash distinto
  Dado un IUploadSource cuyo contenido no coincide con el sha256 de los metadatos
  Cuando termina el último PATCH
  Entonces el resultado es HashMismatch

Escenario: respuesta perdida del último PATCH
  Dado un proxy de pruebas que descarta la respuesta del último PATCH
  Cuando el cliente reintenta
  Entonces consulta GET /api/uploads/{uploadId} y devuelve el resultado guardado sin volver a subir

Escenario: permiso denegado, uploadId de otro Dispositivo
  Dado el uploadId de una subida del "Móvil"
  Cuando el cliente del "Portátil" crea el recurso
  Entonces el resultado es un ProtocolException con status 404 y code upload_not_found
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Unidad | Codificación de `Upload-Metadata`, trozos, limitador, cancelación por falta de progreso |
| Contrato | `TusServerContract` (0115) contra Device Cloud y contra `tusdotnet` de referencia con este cliente |
| Integración | Servidor en proceso con un proxy de pruebas que corta conexiones y descarta respuestas |

## Notas de diseño
- El cliente tus de pruebas de 0115 puede pasar a usar este; si se hace, sus tests siguen en verde sin cambios.

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
