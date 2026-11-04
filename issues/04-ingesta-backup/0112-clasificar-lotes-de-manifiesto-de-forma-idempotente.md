---
id: 0112
titulo: Clasificar lotes de manifiesto de forma idempotente
epica: E4 Ingesta y protocolo de backup
tipo: feature
tamaño: M
adrs: [ADR-0004, ADR-0012, ADR-0013]
depende_de: [0103, 0107, 0111]
estado: pendiente
---

## Contexto
Decisiones del usuario: lotes de hasta 1000 entradas y 1 MiB con un `batchId` del cliente (reenviarlo devuelve la misma respuesta); respuesta por entrada `unchanged`, `link` o `upload` (con un `uploadId` para una sola entrada) y errores por entrada; los lotes **solo clasifican**; rutas `<Origen>/<ruta relativa>` validadas segmento a segmento; nombres que colisionan al normalizar son error, sin renombrar. Ver [backup.md §2.4](../../docs/modules/backup.md#24-plan-lotes-y-entradas), [§6.4](../../docs/modules/backup.md#64-lotes-del-manifiesto) y protocolo-backup.md §4.5.

## Alcance
- `SubmitManifestBatch` y `POST /api/backup/runs/{id}/manifest`: límite de cuerpo antes de deserializar (`413 batch_too_large`), entradas por lote, plan máximo (`413 plan_too_large`), `Planning` + `Open` bajo bloqueo (`409 plan_closed`, `409 run_not_active`).
- Idempotencia por `batchId`: mismo cuerpo canónico → respuesta guardada (también con el plan cerrado o la Ejecución terminada); otro cuerpo → `409 batch_id_reused`.
- Validación por entrada: `unknown_source`, `invalid_path`, `invalid_name` (con `ValidateName`), `invalid_size`, `invalid_mtime`, `invalid_hash`, `max_depth_exceeded`, `duplicate_entry`, `name_conflict` (misma clave normalizada), `conflicting_entries` (fichero y borrado en la misma ruta); aviso `future_mtime`.
- Clasificación fuera de la transacción de la Ejecución: `GetCurrentFilesAsync` (`unchanged`) e `IsBlobLinkableAsync` con el usuario del Dispositivo (`link`, prueba de posesión de [Q71](../../docs/research/04-handoff-especificador.md#preguntas-abiertas)); el resto `upload`.
- Registro de las subidas en Ingest en `Waiting` (`RegisterAsync`) con su `UploadGrant`; si al guardar el lote el plan ya no está `Open`, se cancelan (`CancelUploadsAsync`) y se responde `409 plan_closed` (backup.md §6.13, C4).
- `EntryId` determinista (UUID v5 de `runId`, `batchId`, `RequestHash` y posición) usado como `GrantKey`; si otra petición guardó antes el mismo `batchId`, se devuelve su respuesta (mismo cuerpo) o se cancelan las subidas propias y se responde `409 batch_id_reused` (otro cuerpo) (backup.md §6.13, C16).
- Borrados: `accepted` con `DeleteMode = propagate` en la instantánea; `ignored_keep_mode` con `keep`. Se resuelven en 0120.
- `LastActivityAt` y `ReservedShareBytes` de cada entrada (`size` para `link` y `upload`).

## Fuera de alcance
- Cierre del plan y reserva (0113). Subidas (0115). Aplicar borrados (0120). Límite de peticiones por minuto (0126).

## Criterios de aceptación
```gherkin
Escenario: clasificar un lote
  Dado una Ejecución en Planning del Job "Cámara" (origen "DCIM"), con "DCIM/a.jpg" ya respaldado con hash H1, un Blob H2 con una Versión anterior de "lucia" y ningún Blob H3
  Cuando el agente envía un lote con "a.jpg" (H1), "b.jpg" (H2) y "c.jpg" (H3)
  Entonces la respuesta es unchanged, link y upload con un uploadId, y la subida de "c.jpg" existe en Ingest en estado Waiting

Escenario: sin prueba de posesión no hay link (Q71)
  Dado un Blob H4 subido solo por "pablo"
  Cuando el "Móvil" de "lucia" envía una entrada con H4
  Entonces la respuesta es upload

Escenario: reenviar el mismo lote
  Dado un lote aceptado con batchId B1
  Cuando el agente lo reenvía con el mismo cuerpo
  Entonces recibe exactamente la misma respuesta, con los mismos uploadId, y no se duplican entradas

Escenario: el mismo lote dos veces a la vez (C16)
  Dado un lote B2 con 3 entradas upload
  Cuando el agente lo envía dos veces en paralelo
  Entonces ambas respuestas son idénticas, cada entrada tiene una sola subida en Ingest y el lote se guarda una vez

Escenario: error, mismo batchId con otro contenido
  Dado el lote B1 aceptado
  Cuando el agente envía B1 con una entrada distinta
  Entonces responde 409 batch_id_reused

Escenario: errores por entrada
  Dado un lote con "../x.jpg", "2026/a.jpg" y "2026/A.JPG", una entrada con hash "sha256:ABC" y otra con origen "Música"
  Cuando el agente lo envía
  Entonces responde 200 con invalid_path, la primera aceptada, name_conflict, invalid_hash y unknown_source

Escenario: fecha futura
  Dado una entrada con mtime dentro de 3 días
  Cuando se envía
  Entonces se clasifica normalmente con el aviso future_mtime

Escenario: error, lote demasiado grande
  Dado un cuerpo de 1,5 MiB
  Cuando se envía
  Entonces responde 413 batch_too_large sin procesarlo

Escenario: lote que llega mientras se cierra el plan
  Dado un lote que ya clasificó y registró sus subidas y una Ejecución que pasa a PlanPhase Closing antes de que se guarde (gancho de pausa; el harness fija Closing con el repositorio de 0106)
  Cuando el lote intenta guardarse
  Entonces responde 409 plan_closed y sus subidas registradas quedan Cancelled

Escenario: permiso denegado, Ejecución de otro Dispositivo
  Dado una Ejecución del "PC" de "lucia"
  Cuando el "Móvil" envía un lote a ella
  Entonces responde 404 run_not_found y se audita backup.access.denied
```

## Tests requeridos
| Capa (ADR-0017) | Qué se prueba |
|---|---|
| Dominio | Clave normalizada de rutas (propiedad: `..` nunca es válido; dos rutas con la misma clave colisionan siempre) |
| Aplicación | Clasificación y validaciones con fakes; idempotencia (propiedad: reenviar un lote cualquiera devuelve la misma respuesta) |
| Integración | Endpoint con PostgreSQL + FileSystem; lote de 1000 entradas; carrera con el cierre (C4) |

## Notas de diseño
- El hash del cuerpo canónico (`RequestHash`) es de la reserialización del JSON con las entradas en el orden recibido (decisión local).
- Minúsculas obligatorias en el hash del protocolo (decisión local).

## Definición de hecho
- [ ] Criterios de aceptación cubiertos por tests automatizados
- [ ] Tests de arquitectura en verde
- [ ] Documentación del módulo actualizada si cambia un contrato
- [ ] Sin decisiones nuevas sin registrar (ADR o nota en el PR)
