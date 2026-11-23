# ADR-0015: Réplica a destinos externos tras un puerto (S3 desarrollado, fuera de pruebas del MVP)

- Estado: Sustituido parcialmente por [ADR-0043](0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) (cifrado obligatorio en lugar de opcional por vínculo) y [ADR-0044](0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) (retención acotada en el GC en lugar de sin límite) (E11, 2026-11-23; el resto sigue vigente, complementado por [ADR-0040](0040-puerto-minimo-de-destinos-de-export-y-replica.md) y [ADR-0045](0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md))
- Fecha: 2026-11-04

## Contexto y problema
Enfoque híbrido: el servidor puede replicar a una nube externa. En el MVP no se usará nube, pero la configuración debe existir en el panel de administración y la réplica S3 debe quedar desarrollada.

## Decisión
- Puerto `IReplicationTarget`:
  ```csharp
  interface IReplicationTarget {
    TargetCapabilities Capabilities { get; } // versiones, cifrado, árbol legible
    Task<RemoteRef> PutBlobAsync(BlobHash h, Stream s, long size, CancellationToken ct);
    Task PutManifestAsync(ReplicaManifest m, CancellationToken ct); // metadatos de versiones/árbol
    Task<bool> HasAsync(BlobHash h, CancellationToken ct);
    Task DeleteAsync(RemoteRef r, CancellationToken ct);
  }
  ```
- Adaptadores:
  - `S3` (desarrollado y con tests de contrato contra el motor local; sin pruebas contra AWS en el MVP).
  - `LocalDisk` (en el MVP, ver [ADR-0019](0019-export-disco-externo.md)).
  - `GoogleDrive` y `OneDrive` (posteriores).
  - `Rclone` sidecar opcional para otros backends.
- `ReplicationBinding` por espacio o carpeta con programación, modo (espejo de la versión actual o completo con versiones) y cifrado ([ADR-0014](0014-cifrado.md)).
- Estado de réplica por destino (`ReplicaState`) para deltas idempotentes; el GC no borra blobs con réplicas pendientes.
- UI de administración: alta y edición de destinos por tipo de adaptador, test de conexión y estado.

## Consecuencias
- Positivas: añadir una nube es añadir un adaptador.
- Negativas: cada proveedor tiene cuotas y límites de API que hay que manejar (reintentos y backoff).
