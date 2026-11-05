---
id: 0117
titulo: Consultar el estado de una subida y reintentar su finalización
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: S
adrs: [ADR-0012, ADR-0013]
depende_de: [0116]
estado: pendiente
---

## Contexto
tus no tiene forma de repetir la finalización de una subida ya completa. Si el agente pierde la respuesta del último `PATCH`, o la finalización quedó en `PendingRetry` porque el GC estaba borrando el Blob, necesita consultar el resultado y reintentar sin volver a subir. Ver [ingest.md §6.4](../../docs/modules/ingest.md#64-finalización) y [§7.2](../../docs/modules/ingest.md#72-rest).

## Alcance
- `GetUploadStatus` y `GET /api/uploads/{uploadId}`: estado, `offset`, `size`, resultado (`created`, `unchanged`, `superseded`), `versionId`, `nodeId` o `error {code, retryable}`.
- `RetryFinalize` y `POST /api/uploads/{uploadId}/finalize`: `Received` o `PendingRetry` → finalización de 0116; `Committed` → el resultado guardado sin trabajar; `Finalizing` con el *lease* vigente → `202 {state: "finalizing"}`; `Receiving`/`Ready` → `409 upload_not_received`; terminal sin éxito → su error.
- Mismas reglas de propiedad que tus (`404 upload_not_found` para otro Dispositivo) y filtro de versión.

## Fuera de alcance
- *Lease* vencido y caducidad de `Received`/`PendingRetry` (0124).

## Criterios de aceptación
```gherkin
Escenario: consultar el resultado tras perder la respuesta
  Dado una subida que terminó en Committed con resultado created
  Cuando el agente llama a GET /api/uploads/{uploadId}
  Entonces responde 200 con state committed, result created y el versionId

Escenario: reintentar tras PendingRetry
  Dado una subida en PendingRetry(blob_unavailable) con su staging y el Blob ya borrado del todo por el GC
  Cuando el agente llama a POST /api/uploads/{uploadId}/finalize
  Entonces responde 200 con result created sin volver a subir los bytes

Escenario: finalize repetido
  Dado una subida Committed
  Cuando el agente llama otra vez a finalize
  Entonces responde 200 con el mismo resultado y no se crea otra Versión

Escenario: último PATCH y finalize a la vez
  Dado una subida que llega a Received
  Cuando a la vez termina el último PATCH y llega un finalize
  Entonces solo uno obtiene el lease; el otro responde 202 con state finalizing y existe una sola Versión

Escenario: error, la subida aún no está completa
  Dado una subida Receiving con la mitad de los bytes
  Cuando el agente llama a finalize
  Entonces responde 409 upload_not_received

Escenario: permiso denegado, subida de otro Dispositivo
  Dado una subida del "PC" de "lucia"
  Cuando el "Móvil" llama a GET /api/uploads/{uploadId}
  Entonces responde 404 upload_not_found y se audita ingest.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Aplicación | Ambos casos de uso con fakes, en cada estado |
| Integración | Endpoints con PostgreSQL; carrera entre el último `PATCH` y `finalize` |

## Notas de diseño
- `finalize` no reinicia una subida `HashMismatch`: para eso está el `replan` de Backup (0118).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
