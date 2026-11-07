# ADR-0028: Subida interactiva desde la PWA por tus a través de Ingest

- Estado: Aceptado
- Fecha: 2026-11-07
- Complementa a [ADR-0012](0012-protocolo-subida-tus.md) (no lo sustituye ni cambia su decisión para los agentes)

## Contexto y problema
[ADR-0012](0012-protocolo-subida-tus.md) fija tus en `/uploads`, autorizado por token, con los metadatos `runId`, `nodePath`, `sha256` esperado, `size` y `mtime`, staging en disco, recálculo del SHA-256 y alta de la Versión al completar. E4 lo especificó solo para los agentes: [Ingest](../modules/ingest.md) recibe una **concesión** (`UploadGrant`) que autoriza Backup a partir de una entrada del manifiesto, exige una Sesión `Device` y deja fuera «las subidas desde la PWA» ([ingest.md §1](../modules/ingest.md#1-responsabilidad-y-límites)).

E5 necesita subir ficheros y carpetas desde el explorador de la PWA. El usuario decidió en la entrevista de E5 (2026-11-07) que se haga con **tus vía Ingest**, como una segunda clase de entrada, y que la autorice Storage. Como cambia el contrato de Ingest y la lista de metadatos de ADR-0012 no encaja (no hay Ejecución ni manifiesto), se registra en este ADR.

## Opciones consideradas
- **A.** Subida por REST con un `POST` multiparte en `DeviceCloud.Api`.
- **B. tus vía Ingest con una segunda clase de concesión**, la **subida interactiva**, autorizada por Storage.
- **C.** Un segundo endpoint tus separado del de los agentes.

## Decisión
**Opción B.**
- Ingest acepta dos clases de concesión: la de **backup** (E4, sin cambios: la emite Backup para una entrada del plan de una Ejecución) y la **interactiva** (E5): la registra una sesión interactiva (`Pwa`) para una carpeta destino, y Storage la autoriza con `write` sobre esa carpeta.
- Las dos comparten el endpoint `/uploads`, el staging, la admisión en el staging global, el recálculo del SHA-256 en el servidor, el alta del Blob y de la Versión con las fachadas de Storage, los límites de tamaño y de trozo y la caducidad por inactividad.
- La subida interactiva **no reserva cuota**: al registrarla se hace una comprobación previa no vinculante y, al crear la Versión, se aplica la regla normal de admisión, que cuenta lo reservado por los backups en curso ([arquitectura §5.5b](../research/03-arquitectura-propuesta.md#55b-cuotas-y-miniaturas)).
- La subida interactiva solo la usa el usuario de una Sesión `Pwa`: un Token, una Sesión `OAuthClient` o una Sesión `Device` no la registran (`403 interactive_session_required`). Se autoriza con los permisos efectivos de ese principal (`write` sobre la carpeta destino). En la Sesión `Pwa`, el superadmin y el admin asignado usan sus bases, auditadas como cualquier acceso privilegiado; como ninguna otra sesión registra subidas interactivas, las bases `AdminAssignment` y `Superadmin` nunca se aplican a una subida fuera de `Pwa` ([ADR-0023](0023-precisiones-de-e3-al-modelo-de-autorizacion.md), [ADR-0025](0025-control-total-del-superadmin-solo-en-sesiones-pwa.md)).
- **Metadatos tus** de una subida interactiva: solo `uploadId` es obligatorio. El nombre, la carpeta, el tamaño y la fecha salen de la concesión. El hash esperado es **opcional**: si el cliente lo envía, se compara con el recalculado (`460 hash_mismatch`); si no, el SHA-256 que calcula el servidor es el del Blob. Así la PWA no tiene que calcular el hash de ficheros grandes en el navegador. Es una propuesta pendiente de confirmación ([Q93](../research/04-handoff-especificador.md#preguntas-abiertas)). Para las concesiones de backup, los seis metadatos de ADR-0012 siguen siendo obligatorios ([Q79](../research/04-handoff-especificador.md#preguntas-abiertas)).
- **Conflicto de nombre**: la PWA lo detecta antes de subir y la concesión lleva la política elegida (nueva Versión, mantener ambos con `nombre (1).ext`, o fallar si ya existe). El servidor la aplica **al crear la Versión**, bajo los bloqueos de Storage, para resolver las carreras con las reglas de E2.

## Consecuencias
- Positivas:
  - Un solo camino de bytes, con la misma verificación, el mismo staging y los mismos límites para los agentes y la PWA; las subidas grandes desde el móvil se reanudan tras un corte.
  - Ingest sigue sin conocer los Jobs; Storage sigue siendo quien decide si se puede escribir.
- Negativas:
  - El modelo de la subida en Ingest gana una clase y campos opcionales (Dispositivo, Ejecución y reserva pasan a ser opcionales).
  - Sin hash del cliente, la integridad de la transferencia se apoya en TLS y en los desplazamientos de tus, no en una comparación extremo a extremo.
- **Punto pendiente**: el hash opcional del cliente es una propuesta del agente, no del usuario ([Q93](../research/04-handoff-especificador.md#preguntas-abiertas)). El ADR está `Aceptado` porque su decisión central (tus vía Ingest, segunda clase de concesión autorizada por Storage, sin reserva) es del usuario. Si el usuario elige la alternativa de Q93 (hash obligatorio calculado en el navegador), ese punto se registrará en un ADR nuevo que sustituya a este en lo que cambie, sin editarlo.
- Implementación: [ingest.md §12](../modules/ingest.md#12-subida-interactiva-desde-la-pwa-e5), [storage.md §12.6](../modules/storage.md#126-conflictos-de-nombre-al-crear-versiones-y-consulta-de-rutas) e issues [0145](../../issues/05-pwa/0145-resolver-conflictos-de-nombre-al-crear-versiones-y-consultar-rutas.md), [0146](../../issues/05-pwa/0146-registrar-subidas-interactivas-autorizadas-por-storage.md) y [0147](../../issues/05-pwa/0147-recibir-subidas-interactivas-por-tus-y-finalizarlas.md).
