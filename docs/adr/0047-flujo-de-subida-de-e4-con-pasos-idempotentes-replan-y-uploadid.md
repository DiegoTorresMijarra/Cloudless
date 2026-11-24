# ADR-0047: Flujo de subida de E4 con pasos idempotentes, `replan` y el metadato `uploadId`

- Estado: Aceptado (decisión del usuario D1 del 2026-11-24, auditoría de coherencia del proyecto: se registra lo especificado en E4 y se aceptan este ADR y ADR-0012; el contenido son decisiones del usuario de E4 y decisiones locales del agente ya aceptadas en los PR #9 y #10, sin decisiones nuevas)
- Fecha: 2026-11-24
- Complementa a [ADR-0012](0012-protocolo-subida-tus.md) (no lo sustituye): precisa cómo se cumple su decisión en E4. Relacionado con [ADR-0026](0026-link-solo-con-prueba-de-posesion.md) y [ADR-0028](0028-subida-interactiva-desde-la-pwa-por-tus.md)

## Contexto y problema
[ADR-0012](0012-protocolo-subida-tus.md) fija las subidas resumibles con tus en `/uploads`, con cinco metadatos de creación (`runId`, `nodePath`, `sha256`, `size`, `mtime`), staging en disco local, recálculo del SHA-256 y, si coincide, el Blob y la `FileVersion` «en una transacción». Si el hash no coincide, se rechaza la subida y el cliente reintenta.

E4 ([ingest.md §6](../modules/ingest.md#6-flujos), [backup.md §6.6–§6.9](../modules/backup.md) y [protocolo-backup.md §4](../modules/protocolo-backup.md)) concretó ese flujo con decisiones del usuario (2026-11-04, Q77, Q79, Q82) y decisiones locales aceptadas en los PR #9 y #10. Tres puntos van más allá del texto de ADR-0012 y la auditoría de coherencia del 2026-11-24 pidió registrarlos en un ADR (D1):
- la Versión no se crea «en una transacción» que abarque el Blob y los metadatos, sino en **pasos idempotentes**;
- el reintento tras un hash que no coincide es una operación del protocolo, **`replan`**;
- la creación tus lleva un **sexto metadato**, `uploadId`, que es el que liga la subida a la entrada autorizada del plan.

## Opciones consideradas
- **A.** Una transacción que abarque el `PUT` del Blob en el motor y el alta de la Versión: imposible entre PostgreSQL y el motor S3, y mantendría bloqueos de fila durante una escritura larga.
- **B. Pasos idempotentes** con exclusión por *lease* y transacciones cortas en cada esquema, de modo que una caída en cualquier punto se resuelve repitiendo el paso.

## Decisión
**Opción B**, tal como está especificada en E4.

1. **Concesión antes de los bytes y metadato `uploadId`.** Backup registra cada entrada `upload` del plan en Ingest (`RegisterAsync`) y la entrada recibe un `uploadId` aleatorio de 128 bits. La creación tus (`POST /uploads`) lleva **los cinco metadatos de ADR-0012 más `uploadId`**, todos obligatorios en las subidas de backup (`400 upload_metadata_missing`, decisión del usuario en Q79). El servidor toma la ruta, el hash, el tamaño y el `mtime` **de la entrada autorizada**; los cinco de ADR-0012 solo se comparan con ella (`400 upload_metadata_mismatch`), para que un agente que se equivoca de entrada falle al crear y no tras subir el fichero. Un `uploadId` de otro Dispositivo responde `404`.
2. **Pasos idempotentes en lugar de una transacción única** ([ingest.md §6.4 y §6.6](../modules/ingest.md#64-finalización)). Al completar la subida:
   1. reclamación con un *lease* (`FinalizeToken`, transacción corta);
   2. recálculo del SHA-256 sobre el staging, sin transacción abierta;
   3. `StoreBlobAsync` (reserva por hash antes del `PUT`; `Stored` o `AlreadyPresent`);
   4. comprobación previa al alta (cancelación pedida, Dispositivo activo);
   5. `EnsureFolderPathAsync` y `CommitVersionAsync`, cada uno en su propia transacción de Storage e idempotente por (`BlobHash`, `SourceMTime`);
   6. registro del resultado, condicionado al `FinalizeToken`.

   Ninguna transacción de Ingest ni de Backup queda abierta mientras se llama a Storage o se lee el staging. Si el proceso cae, el *lease* vence y el paso se repite (`PendingRetry`, `POST /api/uploads/{uploadId}/finalize`). La Versión se crea **al completar cada subida**, y una Ejecución cortada conserva lo ya subido. Esto es lo que este ADR entiende por la «transacción» de ADR-0012: el resultado es atómico para quien lo consulta (la subida acaba `Committed` con su Versión o en un estado de fallo explícito), aunque no lo produzca una única transacción.
3. **`replan` tras un hash que no coincide** ([backup.md §6.8](../modules/backup.md#68-reintento-tras-hash_mismatch), [protocolo-backup.md §4.10](../modules/protocolo-backup.md#410-post-apibackuprunsidreplans)). Si el SHA-256 recalculado no es el de la concesión, se borra el staging y se responde `460 hash_mismatch` (código de tus). Como el plan ya está cerrado, el agente recalcula el hash y llama a `POST /api/backup/runs/{id}/replans {entryId, size, mtime, sha256}`. Reglas:
   - solo para entradas en `HashMismatch` (`409 entry_not_replannable`) y con la Ejecución en `Uploading`;
   - es idempotente: el mismo `replan` devuelve la misma respuesta sin sumar intentos;
   - la entrada se reclasifica (`unchanged`, `link` o `upload` con un `uploadId` nuevo ya activado con la reserva);
   - tras `HashMismatchMaxAttempts` (3) intentos, la entrada pasa a `Skipped(file_changing)` y se reintenta en la siguiente Ejecución.
4. **Staging**: en el disco local del servidor detrás de `IUploadStagingStore`. El staging en S3 multiparte que ADR-0012 dejaba abierto «si el spike lo aconseja» queda fuera de E4. Si S3 lo aconseja, será otro adaptador del mismo puerto con la misma suite de contrato.
5. **Autenticación**: las subidas de backup usan la Sesión `Device` del Dispositivo. La subida interactiva de la PWA usa la Sesión `Pwa` y solo exige `uploadId` ([ADR-0028](0028-subida-interactiva-desde-la-pwa-por-tus.md)).

## Consecuencias
- Positivas:
  - Una caída en cualquier paso se resuelve repitiéndolo, sin Versiones a medias ni bloqueos largos entre esquemas.
  - Un agente equivocado falla al crear la subida, no tras transferir el fichero.
  - Un fichero que cambia mientras se sube tiene un camino de reintento acotado.
- Negativas:
  - Hay estados intermedios visibles (`Finalizing`, `PendingRetry`) que el agente y los trabajos periódicos tienen que tratar.
  - El protocolo gana una operación propia (`replan`) además de tus.
- Implementación: [ingest.md §6–§7](../modules/ingest.md#6-flujos), [backup.md §6.6–§6.9](../modules/backup.md), [protocolo-backup.md §4](../modules/protocolo-backup.md) e issues 0105, 0107, 0115–0118, 0124, 0131 y 0134.
