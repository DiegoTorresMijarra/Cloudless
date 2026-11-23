# ADR-0040: Puerto mínimo de Destinos de export y réplica, con sesión por Ejecución

- Estado: Aceptado
- Fecha: 2026-11-23
- Complementa a [ADR-0015](0015-replica-nube-externa.md) (no lo sustituye ni cambia su decisión): concreta la firma del puerto `IReplicationTarget` que ADR-0015 esbozaba por Blob. Aplica [ADR-0019](0019-export-disco-externo.md) y la resolución de [Q29](../research/04-handoff-especificador.md#preguntas-abiertas)

## Contexto y problema
[ADR-0015](0015-replica-nube-externa.md) decide un puerto `IReplicationTarget` con adaptadores (`S3`, `LocalDisk`, nubes) y lo esboza **por Blob**: `PutBlobAsync`, `HasAsync`, `DeleteAsync` y un `PutManifestAsync` con «metadatos de versiones/árbol». Añade `ReplicationBinding` (qué se replica, con qué pauta y modo) y `ReplicaState` (estado por Destino para deltas idempotentes).

[ADR-0019](0019-export-disco-externo.md) hace del disco externo «un destino más de ADR-0015» (`LocalDisk`), pero con un formato que no es un almacén de Blobs: un **árbol legible** con la Versión actual de cada fichero, un CAS opcional con las Versiones anteriores (`versions/{hh}/{hash}`), un manifiesto SQLite, un volcado de la base de datos, una papelera del disco y un marcador. El estado del incremental vive en el propio disco (el manifiesto), porque el disco se desconecta, se lleva a otro sitio y puede volver con otro contenido.

[Q29](../research/04-handoff-especificador.md#preguntas-abiertas) (resuelta) dejó a E10 definir el puerto, `ReplicationBinding` y `ReplicaState` mínimos, y a E11 el adaptador S3 y la UI genérica. En la entrevista de E10 (2026-11-23) el usuario decidió: el puerto de ADR-0015 por Blob no encaja con un árbol legible; hay que definir un **puerto mínimo** que sirva a `LocalDisk` y al S3 de E11, en un ADR nuevo que complemente a ADR-0015 sin editarlo.

## Opciones consideradas
- **A.** Mantener el puerto por Blob de ADR-0015 y que `LocalDisk` interprete cada `PutBlob` como «escribir en el árbol»: el adaptador no sabe en qué ruta va un Blob (un mismo Blob puede ser varios ficheros), ni si es la Versión actual o una anterior, ni cuándo termina una pasada.
- **B. Puerto con sesión por Ejecución**: el caso de uso abre una sesión exclusiva sobre el Destino, consulta el estado de réplica que guarda el propio Destino, escribe ficheros del árbol, Blobs del CAS, metadatos y (si el Destino lo admite) el volcado, mueve a la papelera del Destino lo que sobra y confirma la pasada. Cada adaptador declara lo que admite con `TargetCapabilities`.
- **C.** Dos puertos distintos, uno para discos y otro para nubes: duplicaría el motor del export, la planificación y la suite de contrato.

## Decisión
**Opción B.** El puerto vive en `DeviceCloud.Replication.Application`:

```csharp
public interface IReplicationTarget
{
    string Kind { get; }                                         // "LocalDisk" (E10), "S3" (E11)
    TargetCapabilities Capabilities { get; }                     // ReadableTree, ContentAddressedVersions, DbDump, Trash, Encryption
    Task<TargetProbe> ProbeAsync(TargetLocation location, CancellationToken ct);          // conectado, identidad, marcador, espacio libre, reglas de nombres
    Task<OpenSessionResult> OpenSessionAsync(TargetLocation location, ReplicaSessionRequest request, CancellationToken ct);
    // OpenSessionResult = Opened(IReplicaSession) | NotConnected | MarkerMismatch(reason) | Locked(holder, since) | UnsupportedFormat(version)
}

public interface IReplicaSession : IAsyncDisposable            // exclusiva: una por Destino; Dispose libera el bloqueo
{
    ReplicaFormatInfo Format { get; }                            // versión del formato y del manifiesto, Ejecución confirmada anterior
    // ReplicaState: lo que el Destino ya tiene (en LocalDisk, el manifiesto del disco; en S3, la tabla ReplicaState)
    Task<ReplicaEntry?> GetTreeEntryAsync(ReplicaPath path, CancellationToken ct);
    IAsyncEnumerable<ReplicaEntry> ListTreeEntriesAsync(CancellationToken ct);
    Task<bool> HasBlobAsync(string sha256, CancellationToken ct);                         // ADR-0015: HasAsync
    // Árbol legible (Versión actual)
    Task<TreeWriteResult> PutTreeFileAsync(ReplicaPath path, TreeFileMeta meta, Stream content, CancellationToken ct);
    Task<TreeWriteResult> MoveTreeFileAsync(ReplicaPath from, ReplicaPath to, CancellationToken ct);
    // CAS de Versiones                                                                     // ADR-0015: PutBlobAsync
    Task<BlobWriteResult> PutBlobAsync(string sha256, long size, Stream content, CancellationToken ct);
    // Metadatos (ADR-0015: PutManifestAsync), por lotes
    Task PutMetadataAsync(ReplicaMetadataBatch batch, CancellationToken ct);
    // Papelera del Destino (ADR-0015: DeleteAsync se convierte en «mover a la papelera»; la purga la decide el caso de uso)
    Task MoveToTrashAsync(ReplicaRef item, TrashReason reason, CancellationToken ct);
    Task<TrashPurgeResult> PurgeTrashAsync(DateTimeOffset olderThan, IReadOnlySet<string> protectedHashes, CancellationToken ct);
    // Volcado de la base de datos (solo si Capabilities.DbDump)
    Task<IDbDumpWriter> BeginDbDumpAsync(Guid runId, CancellationToken ct);
    // Verificación y confirmación
    Task<VerifyResult> VerifyAsync(VerifySelection selection, CancellationToken ct);
    Task CommitAsync(ReplicaRunSummary summary, CancellationToken ct);                   // confirma la pasada (y el volcado, si lo hay)
    Task<DiskSpace?> GetSpaceAsync(CancellationToken ct);
}
```

- **`ReplicationBinding`** (ADR-0015) es **qué** se replica: una fila por raíz del perfil de un Destino (un Nodo, o «servidor completo»), con su modo (`Current` o `WithVersions`). La pauta y el disparo son del Destino en E10 (decisión del usuario: «disparo configurable por disco»); E11 podrá añadirlos por vínculo sin cambiar el puerto.
- **`ReplicaState`** (ADR-0015) es **lo que el Destino ya tiene**, y se lee a través de la sesión: en `LocalDisk` lo guarda el manifiesto del propio disco (`.devicecloud/manifest.sqlite`, fuente de verdad del incremental de ADR-0019); en el S3 de E11 lo guardará una tabla del esquema `replication`. El caso de uso no sabe dónde vive.
- **Qué decide el caso de uso y qué el adaptador**: el motor del export (inventario, comparación por hash, qué va al árbol, al CAS o a la papelera, orden de confirmación, verificación por muestreo, límites) está en `Replication.Application` y es el mismo para todos los adaptadores. El adaptador solo sabe escribir en su medio de forma atómica e idempotente: una escritura repetida con el mismo contenido no cambia nada y una escritura interrumpida no deja nada a medias visible.
- **Capacidades**: un adaptador que no admite algo lo declara y el caso de uso no lo pide (`LocalDisk`: árbol legible, CAS, volcado y papelera, sin cifrado en E10; S3 de E11: CAS y cifrado, sin árbol legible). Pedir lo que no admite es un error de programación (`NotSupportedException`), cubierto por la suite.
- **Suite de contrato** (ADR-0017): `ReplicationTargetContract` en `tests/Contracts`, con un adaptador en memoria de referencia; cada adaptador la hereda. Cubre idempotencia, escritura interrumpida, sesión exclusiva, papelera y purga con hashes protegidos, verificación que detecta corrupción, nombres que el medio no admite y reapertura tras una caída.
- **Retención en el GC**: el puerto no retiene Blobs en el servidor. `LocalDisk` **no** implementa `IBlobHoldProvider` (decisión del usuario, E10): el export copia lo que existe al ejecutarse. E11 decidirá si el S3 lo implementa (ADR-0015: «el GC no borra blobs con réplicas pendientes»).
- **Cifrado** ([ADR-0014](0014-cifrado.md)): el puerto deja el sitio (`Capabilities.Encryption`, `IContentCipher` por Destino) pero en E10 el export es **solo en claro** (decisión del usuario); el modo cifrado es de E11.

## Consecuencias
- Positivas:
  - Un solo motor para el disco del servidor, el del PC (el agente usa la misma biblioteca de formato, [ADR-0041](0041-export-en-el-pc-ejecutado-por-el-agente-con-la-sesion-del-dispositivo.md)) y el S3 de E11.
  - El incremental no depende de que el servidor recuerde qué hay en el disco: si el disco se vacía, se cambia o vuelve de otra máquina, el manifiesto manda.
  - Las operaciones de ADR-0015 siguen existiendo (`PutBlob`, `Has`, `PutManifest`, borrar como «a la papelera»), dentro de una sesión.
- Negativas:
  - Un puerto más ancho que el de ADR-0015: más superficie que la suite de contrato tiene que cubrir.
  - El S3 de E11 tendrá que guardar su `ReplicaState` en el servidor y aceptar que una sesión exclusiva no es natural en un servicio remoto (la implementará con un bloqueo en la base de datos).
- Implementación: [replication.md §3](../modules/replication.md#3-puertos) e issues 0349–0355.
