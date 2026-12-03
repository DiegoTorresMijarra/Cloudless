# Módulo Replication: réplica a S3 (E11)

Ampliación de E11 del módulo Replication: Destino `S3` (réplica cifrada a un servicio compatible con S3), clave maestra y kit, vínculos de réplica, papelera remota y Object Lock, retención en el GC, restauración desde la réplica, relevo entre servidores y destinos salientes. El núcleo del módulo (E10: export a disco externo, volcado de la base de datos y reconstrucción del servidor) está en [replication.md](replication.md); las referencias «§N» sin fichero de este documento apuntan a sus propias secciones, y las del núcleo se enlazan como «replication.md §N».

> Este contenido era la §18 «Ampliaciones de E11: réplica a S3» de [replication.md](replication.md); se movió aquí sin cambios salvo la numeración (§18.N pasa a §N) y los enlaces.

> **Ampliado por E11** (2026-11-23; issues [0399](../../issues/11-replica/0399-modelar-el-dominio-de-la-replica-s3.md)–[0447](../../issues/11-replica/0447-cubrir-la-auditoria-de-e11.md)). Decisiones del usuario de la entrevista de E11 (registro en [epica-11.md](../prompts/epica-11.md)) aplicadas tal cual; ADRs nuevos [0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md) (cifrado y clave maestra; sustituye parcialmente a [ADR-0014](../adr/0014-cifrado.md)), [0044](../adr/0044-replica-s3-con-estado-en-el-servidor-papelera-remota-y-retencion-acotada.md) (réplica S3, estado en el servidor, papelera remota, retención en el GC, destinos salientes; con ADR-0043, sustituye parcialmente a [ADR-0015](../adr/0015-replica-nube-externa.md)) y [0045](../adr/0045-restauracion-desde-la-replica-y-relevo-entre-servidores.md) (restauración y relevo). Lo que no sale de ellos está marcado **(decisión local)**; las cifras propias, **propuesta local**. Las preguntas Q129–Q132 las resolvió el usuario en la revisión del PR #23 (U1–U6, registro en [epica-11.md](../prompts/epica-11.md#revisión-del-pr-23-2026-11-23)); [Q133](../research/04-handoff-especificador.md#preguntas-abiertas) (proteger el anillo de Data Protection en reposo) la resolvió el usuario después, el mismo día, con [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md): el anillo va cifrado con un certificado de la instalación (§8, §24; issues 0449 y 0450). Lo que depende del **spike S1** (motor S3 local, 0001 y 0002, pendientes) está marcado **«a revisar con S1»**.

## 1. Responsabilidad y límites

E11 añade a Replication el tipo de Destino **`S3`** (réplica a un servicio compatible con S3), con:
- **Destinos de réplica**: alta con clave maestra y kit de recuperación, conexión (endpoint, región, estilo de direcciones, contenedor del proveedor, prefijo y credenciales), test de conexión, papelera remota, Object Lock, ventana horaria y ancho de banda, habilitar, reconectar, conectar una réplica existente (tomando el relevo o **solo lectura**, para explorar, restaurar y hacer simulacros, U5) y baja (conservando o borrando lo remoto).
- **Vínculos de réplica** por Espacio o carpeta (o servidor completo con volcado), cada uno con su modo y su pauta.
- **Ejecuciones de réplica**: inventario en una instantánea (el de E10), subida incremental al CAS cifrado, manifiesto cifrado, papelera remota, volcado cifrado, verificación y confirmación.
- El **estado de réplica** en el servidor, la **reconciliación** con el proveedor y el **relevo** entre servidores.
- La **retención en el GC** (`IBlobHoldProvider`) acotada.
- La **restauración** de Nodos sueltos desde la PWA y la **reconstrucción completa** desde la réplica.
- El **cifrado** (`IContentCipher`) y la **custodia** de la clave.
- La **UI genérica** de Destinos por tipo de adaptador.

**No** hace: Drive, OneDrive ni Rclone (fuera de E11, decisión del usuario); pruebas contra proveedores reales (decisión del usuario: los perfiles quedan documentados sin probar, §22); cifrado del export a disco (`LocalDisk` sigue en claro, [replication.md §1](replication.md#1-responsabilidad-y-límites)); rotación de la clave maestra en sitio (§8). `LocalDisk` no cambia.

**Quién** (decisión del usuario): solo el **superadmin en su Sesión `Pwa`** (ADR-0025) crea y gestiona Destinos S3 (sus credenciales son de la instancia) y sus vínculos. Los admins no tienen permiso especial: la acción `admin` sobre un Nodo **no** configura su réplica (discrepancia con el glosario registrada y resuelta en [Q131](../research/04-handoff-especificador.md#preguntas-abiertas)). **Restaurar** Nodos desde la réplica lo puede hacer cualquier usuario con `restore` y `read` sobre el Nodo (U3, resuelve Q132; §16). MCP: §19.

**Solo `LocalDisk` en las superficies de E10** **(decisión local, revisión del PR #23)**: las rutas `/api/exports/targets…`, las tools del export (`list_export_targets`, `run_export`, `list_export_candidates`) y la parte de E10 de `configure_replication` (`register`, `update`, `unregister`) solo aceptan Destinos `LocalDisk`; con un Destino de otro tipo responden `404 target_not_found` y los listados lo filtran. Los Destinos S3 solo se gestionan por `/api/replication/targets…` y sus tools propias (§19). Las rutas de Ejecuciones (`/api/exports/runs/{runId}`, `list_export_runs`, `get_export_run`) admiten ambas con la autorización de su tipo.

### Términos

Se usan los del glosario y los de [replication.md §1](replication.md#1-responsabilidad-y-límites). Añadidos al [glosario](../research/01-glosario.md) en E11:

| Término | Definición |
|---|---|
| **Destino de réplica** | (Ya estaba.) En E11, un Destino de tipo `S3`: un prefijo dentro de un contenedor del proveedor de un servicio compatible con S3. En el código, `ReplicationTarget` con `Kind = S3` |
| **Contenedor del proveedor** | El recurso de un servicio S3 que agrupa los objetos (lo crea el usuario en su proveedor). Es un término técnico del proveedor, **no** un Espacio. En el código, `ContainerName` **(decisión local: evitar el término inglés de S3, que el glosario reserva para explicar el Espacio)** |
| **Vínculo de réplica** | Qué se replica a un Destino S3 y cuándo: una raíz (Espacio, carpeta o servidor completo), un modo (solo la Versión actual o también las anteriores) y una pauta. En el código, `ReplicationBinding` |
| **Ejecución de réplica** | Una pasada de un vínculo a su Destino: inventario, subida, papelera remota, metadatos, verificación y confirmación. En el código, `ExportRun` con `Kind = Replicate` |
| **Estado de réplica** | Lo que el servidor sabe que hay en el proveedor (objetos, Nodos, Versiones, confirmaciones). En el código, las tablas `Replica*` (§2) |
| **Papelera remota** | Marca en el manifiesto y en el estado de réplica de lo borrado, purgado, sustituido o fuera de alcance; sus objetos se borran al vencer (30 días por defecto, por Destino) |
| **Retención de Blobs** | Anotación de Replication que impide al GC borrar un Blob que el servidor purgó antes de que llegara a un Destino S3, durante 14 días como mucho |
| **Clave maestra del Destino** | Clave aleatoria de 256 bits de la que se derivan las claves de cifrado y de nombres de un Destino S3 (ADR-0043) |
| **Kit de recuperación de la réplica** | Texto y QR con la clave maestra y los datos del Destino que se entrega una sola vez al superadmin. **No** confundir con el `recovery-kit.txt` del export a disco, que no lleva secretos |
| **Conexión en solo lectura** | Destino S3 conectado a una réplica existente sin relevo, sin Ejecuciones y sin escribir en el proveedor (U5). En el código, `AccessMode = ReadOnly` |
| **Relevo** | Paso de una réplica a otro servidor: identificador de registro nuevo en el marcador; las confirmaciones del anterior dejan de aceptarse (§7) |

## 2. Modelo de datos

Esquema `replication` (ADR-0006). Cambios en las tablas de E10 y tablas nuevas:

```
ReplicationTarget(… E10 …)
     -- Kind{LocalDisk|S3}; State añade PendingKit (alta sin kit confirmado), Reconciling (conectar o reconectar) y Retiring (borrado remoto en curso)
     -- DisabledReason añade remote_taken_over (otro servidor conectó la réplica, §15) y secrets_unreadable
     --   (la clave o las credenciales no se pueden leer con el anillo de Data Protection, §14)
     -- AccessMode{ReadWrite|ReadOnly} (S3): ReadOnly = conexión en solo lectura, sin relevo, sin vínculos activos,
     --   sin Ejecuciones de réplica y sin escribir nada en el proveedor (U5, §15)
     -- Location = Server en los S3; las columnas de disco (DiskIdentity, Connected, ServerMountPath…) quedan nulas
     -- VersionsMode, IncludeDbDump, ScopeKind y Trigger del Destino no se usan en S3: van por vínculo
     -- Encrypt = true siempre en S3 (cifrado obligatorio, decisión del usuario); el dominio rechaza false; LocalDisk sigue en false
     -- como mucho MaxS3Targets (10) S3 no Retired por instancia (propuesta local)

S3TargetSettings(TargetId PK, Profile{Generic|Aws|BackblazeB2|Wasabi|CloudflareR2|SeaweedFs|RustFs},
                 Endpoint, Region, AddressingStyle{Path|VirtualHost}, ContainerName, Prefix,
                 RemoteRegistrationId uuid, KeyId int, KeyCheck bytea(16), KitIssuedAt?, KitConfirmedAt?,
                 ObjectLockMode{Off|Governance|Compliance}, LastProbe jsonb?, RemoteTrashDays int,
                 ConditionalWrites bool (del test de conexión), ChecksumMode{WhenRequired|WhenSupported},
                 UploadBytesPerSecond bigint?, WindowStartLocal time?, WindowEndLocal time?, TimeZoneId,
                 VerifySampleObjects int, VerifyDeepSampleObjects int, VerifyRotationDays int, VerifyCursor text?,
                 ReconcileEveryDays int, LastReconciledAt?, ReconcileRequired bool, ManualRunRequired bool,
                 CredentialsRejectedSince?, ProviderBehindSince?, HoldCapReachedSince?, NextSeq bigint, LastSnapshotSeq bigint?)
     -- único (Endpoint normalizado, ContainerName, Prefix) entre los no Retired: dos Destinos no comparten prefijo
     -- KeyId y KeyCheck no son secretos (columnas permitidas del catálogo de ADR-0042, §8)

ReplicationTargetSecret(TargetId PK, MasterKeyProtected bytea, AccessKeyIdProtected bytea,
                        SecretAccessKeyProtected bytea, SessionTokenProtected bytea?, ProtectedAt)
     -- protegido con Data Protection; EXCLUIDA del volcado (ADR-0042, ADR-0043)

ReplicationBinding(… E10 …)
     -- en S3, por fila: Mode{Current|WithVersions} propio, IncludeDbDump (solo con RootNodeId null = servidor completo),
     -- ScheduleKind{Interval|Cron}, IntervalHours?, CronExpression?, TimeZoneId?, State{Active|Paused|Detached},
     -- ScheduleDueSince?, RunRequestedAt?, RunRequestedByUserId?, RunRequestedVia?, LastRunId?, LastSuccessfulRunAt?,
     -- OverdueSince?, ConsecutiveFailures int, RetryNotBefore? (espera tras un fallo, §13),
     -- ManualRunRequired bool, DetachedLabel? (raíz de un vínculo importado, §15), Version int
     -- la invariante de E10 «todas las filas con el Mode del Destino» sigue solo para LocalDisk (ADR-0040 lo preveía)

ExportRun(… E10 …)
     -- Kind añade Replicate, Reconcile y RemoteDelete; BindingId? (Replicate); Stats añade requests{put,get,head,list,delete,
     -- multipart}, bytesUploaded, objectsUploaded, revived, holdsUploaded, metadataSegments, retries, throttledSeconds

ReplicaObject(TargetId, Sha256, ObjectName, PlainSize, StoredSize, UploadedAt, ProviderVersionId?, RetainUntil?,
              State{Live|Trashed|Purging|Missing}, TrashedAt?, PurgeAfter?, VerifiedAt?, Corrupt bool)   -- PK (TargetId, Sha256)
ReplicaStrayObject(TargetId, ObjectName, FirstSeenAt, StoredSize)          -- objetos remotos desconocidos (§15)
ReplicaStaleVersion(TargetId, ObjectName, ProviderVersionId, RetainUntil?) -- versiones antiguas por borrar con Object Lock
ReplicaSpace(TargetId, SpaceId, Name)
ReplicaNode(TargetId, NodeId, BindingId, SpaceId, ParentNodeId?, Kind, Name, TrashedAt?, PurgeAfter?, TrashReason?)
ReplicaVersion(TargetId, VersionId, NodeId, Sha256, Size, SourceMTime, UploadedAt, IsCurrent, TrashedAt?, PurgeAfter?, TrashReason?)
ReplicaAcl(TargetId, NodeId, PrincipalType, PrincipalId, PrincipalName, Allow, Deny, InheritanceCut)    -- informativa
ReplicaCommit(TargetId, Seq, RunId?, BindingId?, RegistrationId uuid, Kind{Run|Snapshot|Reconcile|Attach}, ObjectName,
              CommittedAt, DumpObjectName?, SnapshotSeq?)                 -- PK (TargetId, Seq)
ReplicaDumpBlob(TargetId, Sha256)                                         -- Blobs del último volcado confirmado
ReplicaLease(TargetId PK, RunId, Holder, AcquiredAt, HeartbeatAt, ExpiresAt)
ReplicaMultipartUpload(TargetId, ObjectName, UploadId, Salt bytea(32), ChunksPerPart int, PlainSize, PartsDone jsonb,
                       RunId, StartedAt)                                  -- la sal no es secreta (va en la cabecera)
ReplicaBlobHold(TargetId, VersionId, BindingId, Sha256, NodeId, SpaceId, AncestorIds uuid[], Name, WasCurrent, Size,
                Reason, HeldSince, ExpiresAt)                             -- PK (TargetId, VersionId)
ReplicaRestoreJob(Id, TargetId, RequestedByUserId, RequestedAsSuperadmin bool, Items jsonb, DestinationFolderId, State{Queued|Running|Completed|
                  CompletedWithErrors|Failed|Cancelled}, EndReason?, Stats jsonb, CreatedAt, StartedAt?, LastActivityAt?, FinishedAt?)
ReplicaRestoreIssue(JobId, Seq, Code, NodeId?, VersionId?, At)            -- como mucho IssueListMax
RestoreProgress(… E10 …)  -- añade SourceKind{Disk|Replica|KeyRingReset} y SourceDescriptor jsonb (sin secretos); `KeyRingReset` lo añade 0449 (certificado perdido, ADR-0046)
```

- Las tablas `Replica*` **viajan en el volcado** (no tienen secretos): un servidor reconstruido sabe qué había en el proveedor en el momento del volcado y lo corrige reconciliando (§15).
- Los nombres de `ReplicaNode` y `ReplicaSpace` están en claro **en la base de datos del servidor**, que ya los tiene; en el proveedor solo van cifrados.

## 3. Estados

```
Destino S3:
  PendingKit ──kit confirmado──▶ Active ──baja (conservar)──▶ Retired
      │                          │  ▲   └──baja (borrar lo remoto)──▶ Retiring ──vacío──▶ Retired
      └──caduca (PendingKitTimeout)──▶ Retired
                                 ▼  │
       Disabled(by_owner | server_restored | remote_taken_over | secrets_unreadable) ──reconectar (los tres últimos) o habilitar (by_owner)──▶ Reconciling ──▶ Active
  Conectar una réplica existente: Reconciling ──▶ Active (ReadWrite, vínculos Detached, tras el relevo) | Active (ReadOnly, sin relevo)
Vínculo:  Active ◀──▶ Paused (lo pausa el superadmin) ; Detached (importado, sin raíz aquí) ──quitar──▶ (borrado; lo suyo a la papelera remota)
```

- `PendingKit` caduca a las 24 h (**propuesta local**) sin subir nada; su secreto se borra.
- `Disabled(server_restored)` lo ponen los pasos de reinicio tras **cualquier** reconstrucción (§16); sale solo por **reconectar** (credenciales y kit), nunca con «habilitar», porque los secretos ya no se pueden leer.
- `remote_taken_over`: el marcador remoto tiene otro identificador de registro (§15). Sale por reconectar, que vuelve a tomar el relevo tras una confirmación.
- `secrets_unreadable`: al abrir una sesión, `IReplicaSecretStore` devuelve `Unreadable` (anillo de Data Protection perdido o cambiado) o `Missing`. El Destino se deshabilita, se avisa con gravedad `Critical` y solo sale por reconectar **(decisión local, revisión del PR #23)**.
- Un Destino `ReadOnly` no tiene Ejecuciones de réplica ni retenciones; se puede pasar a `ReadWrite` reconectándolo con relevo.
- **Motivos de fin** nuevos de una Ejecución de réplica: `Failed` con `credentials_rejected`, `secrets_unreadable`, `container_not_found`, `remote_taken_over`, `provider_behind` (§7; añadido en la auditoría de coherencia del 2026-11-24, I13), `remote_format_unsupported`, `clock_skew`, `key_mismatch` (el `keycheck` remoto no descifra con la clave del Destino), `staging_full` (no cabe el temporal del volcado), `dump_failed`, `dump_timeout`, `dump_tool_too_old`, `inventory_failed` o `unexpected`; `Interrupted` con `provider_throttled`, `provider_unavailable`, `window_closed`, `lease_lost`, `server_restarted` o `max_duration`; `CompletedWithErrors` con `blob_missing`, `blob_hash_mismatch` o `verify_mismatch`.

## 4. Reglas de configuración

| Regla | Código si no se cumple |
|---|---|
| Endpoint absoluto `https`, sin credenciales en la URL ni fragmento, y que cumpla la política de destinos salientes (§17) | `invalid_endpoint` (con `reason`), `destination_not_allowed` |
| `ContainerName` con las reglas de nombres de S3 (3–63, minúsculas, dígitos, `-` y `.`); `Prefix` relativo, sin `..`, como mucho 256 caracteres, terminado en `/` (se añade) | `invalid_connection` (`container_name`, `prefix`) |
| `(Endpoint, ContainerName, Prefix)` no solapado con otro Destino no `Retired` (ni prefijo dentro de otro) | `409 replica_prefix_in_use` |
| Credenciales obligatorias; nunca se devuelven (solo «configuradas» y el identificador de clave de acceso enmascarado) | `invalid_connection` (`credentials`) |
| `RemoteTrashDays` 1–3650 (sin `0`: siempre hay papelera remota); con Object Lock en modo `Compliance`, `RemoteTrashDays + ObjectLockRenewSlack` ≤ `ComplianceMaxRetentionDays` (90, **propuesta local**, U1), es decir, **`RemoteTrashDays` ≤ 83** con los valores actuales (ADR-0049, D4). Se comprueba al activar `Compliance`, al pasar de `Governance` a `Compliance` y al cambiar `RemoteTrashDays` con `Compliance` activo | `invalid_replica_settings` (`compliance_retention_too_long`) |
| Object Lock: `Off` por defecto; `Governance` por defecto al activarlo; `Compliance` como opción avanzada (U1). Solo si el test de conexión lo ve activo en el contenedor y la función está disponible en esta versión (U2, §11). Activarlo, cambiar de modo o subir `RemoteTrashDays` con Object Lock activo exige reautenticación `replica_key` | `object_lock_not_supported`, `object_lock_unavailable`, `403 reauthentication_required` |
| `UploadBytesPerSecond` nulo o 64 KiB/s–10 GiB/s; ventana: las dos horas o ninguna, distintas, en la zona del Destino (puede cruzar la medianoche) | `invalid_replica_settings` |
| Vínculos: raíz `Active` de tipo Nodo raíz de Espacio, `Folder` o `DeviceRoot` (no `File`, decisión del usuario: «por Espacio o carpeta»), o servidor completo; como mucho `MaxBindingsPerTarget` (50); sin raíces anidadas en el mismo Destino | `invalid_binding` (`root_not_found`, `root_kind`, `too_many_bindings`, `nested`) |
| Servidor completo: único vínculo del Destino; `IncludeDbDump` solo con servidor completo; activar el volcado exige reautenticación `export_dump` (decisión del usuario) | `invalid_binding` (`full_server_exclusive`, `dump_requires_full_server`), `403 reauthentication_required` |
| Pauta: `Interval` de 1 a 168 horas o cron de cinco campos con zona IANA y como mucho una ocurrencia por hora; por defecto `Interval` de 24 h (decisión del usuario: diaria) | `invalid_schedule` |
| El Destino replica solo con el kit confirmado | `409 kit_not_confirmed` |

## 5. Puertos

```csharp
// DeviceCloud.Replication.Application (ADR-0043)
public interface IContentCipher
{
    int HeaderLength { get; }
    EncryptingStream CreateEncryptor(ReadOnlySpan<byte> masterKey, ObjectKind kind, string objectName, Stream plaintext,
                                     ReadOnlySpan<byte> salt = default, long startChunk = 0);   // sal aleatoria si no se da
    Stream CreateDecryptor(ReadOnlySpan<byte> masterKey, ObjectKind kind, string objectName, Stream ciphertext);
    string BlobObjectName(ReadOnlySpan<byte> masterKey, string sha256);                          // b/<hh>/<hmac>
    byte[] ComputeKeyCheck(ReadOnlySpan<byte> masterKey, Guid targetId);
}

// Custodia (§8). Adaptador: Data Protection, propósito "DeviceCloud.Replication.TargetSecret.v1".
public interface IReplicaSecretStore
{
    Task SaveAsync(Guid targetId, ReplicaSecrets secrets, CancellationToken ct);      // clave y credenciales
    Task<ReplicaSecretsResult> LoadAsync(Guid targetId, CancellationToken ct);        // Ok(secrets) | Missing | Unreadable
    Task DeleteAsync(Guid targetId, CancellationToken ct);
}

// Ampliación aditiva del puerto de ADR-0040 (ADR-0044, punto 4); la implementa el adaptador S3 (capacidad Readback).
public interface IReplicaReader : IAsyncDisposable
{
    Task<RemoteMarkerRead> ReadMarkerAsync(CancellationToken ct);
    IAsyncEnumerable<RemoteObjectInfo> ListObjectsAsync(RemoteArea area, string? startAfter, CancellationToken ct); // b/, m/, s/, c/, d/
    Task<Stream> OpenObjectAsync(string objectName, CancellationToken ct);                         // cifrado; descifra el llamante
    Task<RemoteHead?> HeadObjectAsync(string objectName, CancellationToken ct);                    // tamaño, checksum, versión
    // Lectura por versión (U2): con versionado, para recuperar la última versión que descifra (§16)
    IAsyncEnumerable<RemoteObjectVersion> ListObjectVersionsAsync(string objectName, CancellationToken ct);
    Task<Stream> OpenObjectVersionAsync(string objectName, string versionId, CancellationToken ct);
}
public interface IReplicaReaderFactory { Task<OpenReaderResult> OpenAsync(TargetLocation location, CancellationToken ct); }

// Comprobación de la conexión (§9, test de conexión).
public interface IReplicaConnectionProbe { Task<ConnectionProbeResult> ProbeAsync(S3ConnectionSpec spec, ReplicaSecrets secrets, CancellationToken ct); }

// Limitador de subida por Destino (§13); IExportThrottle de E10 sigue limitando la lectura de Blobs.
public interface IReplicaUploadThrottle { ValueTask WaitAsync(Guid targetId, long bytes, CancellationToken ct); }
```

- `TargetLocation` de un S3 lleva la especificación de conexión y los secretos ya leídos (nunca se registra en logs; `ToString` redactado).
- `IReplicationTarget.Capabilities` del S3: `ContentAddressedVersions`, `DbDump`, `Trash`, `Encryption` y `Readback`; **no** `ReadableTree`. El motor no llama a `PutTreeFileAsync` ni a `MoveTreeFileAsync` (`NotSupportedException`, cubierto por la suite).
- **Implementación de `IBlobHoldProvider`** (Storage, Q45; §12) en `Replication.Infrastructure`. Storage gana `FilterHeldAsync(IReadOnlyCollection<string>)` en el mismo contrato, aditivo, con implementación por defecto que llama a `IsHeldAsync` ([storage.md §17](storage.md#17-ampliaciones-de-e11)).

Fachadas de otros módulos que usa E11, además de las de [replication.md §3.4](replication.md#34-fachadas-de-otros-módulos-que-usa-replication):
- `IStorageIngestion` (`StoreBlobAsync`, `EnsureFolderPathAsync`, `CommitVersionAsync`, `ValidateName`) para restaurar Nodos (§16; el test de arquitectura de 0350 se amplía para permitirlo). **No** usa `IsBlobAvailableAsync` para restaurar: el contenido siempre sale de la réplica (U3).
- `IAuthorizationService` (Sesión `Pwa` normal, con las bases del superadmin y su auditoría `storage.superadmin.access`, ADR-0023/0025) y `AuthorizeManyAsUserAsync` para filtrar el explorador (§16).
- `IStorageEventHandler<FileVersionPurged>` (retenciones, con los campos nuevos del evento: `SpaceId`, `AncestorIds`, `Name` y `WasCurrent`).
- La política de destinos salientes de la biblioteca común (§17).

## 6. Adaptadores previstos

| Proyecto | Implementa | Notas |
|---|---|---|
| `DeviceCloud.Adapters.Replication.S3` (existe vacío) | `IReplicationTarget`, `IReplicaSession`, `IReplicaReaderFactory`, `IReplicaConnectionProbe` | SDK de AWS para .NET (`AWSSDK.S3`, el de ADR-0005; reintentos del SDK desactivados, los gestiona el adaptador, §14). Conexiones por la biblioteca común de destinos salientes. En el código, el nombre que el SDK impone para el contenedor solo aparece en la llamada al SDK, asignado desde `ContainerName` **(decisión local)**. **Compatibilidad con S3 no AWS** (revisión del PR #23): `RequestChecksumCalculation` y `ResponseChecksumValidation` en `WHEN_REQUIRED` por defecto, configurable por perfil (`ChecksumMode`); `Content-MD5` o checksum explícito donde la API lo exige (`DeleteObjects`, retención de Object Lock); la integridad de cada objeto se comprueba con el SHA-256 propio del contenido cifrado (enviado como checksum cuando el perfil lo admite y, si no, comprobado con el tamaño y la verificación profunda), **nunca** con el ETag, que en multiparte o con cifrado del proveedor no es un MD5 |
| `DeviceCloud.Replication.Infrastructure` | `IContentCipher` (`AesGcmContentCipher`), `IReplicaSecretStore` (Data Protection), `IBlobHoldProvider`, `IReplicaUploadThrottle`, repositorios de las tablas de §2, generador del QR del kit | El QR con `QRCoder` (MIT, salida SVG), aprobado por el usuario ([Q129](../research/04-handoff-especificador.md#preguntas-abiertas)); la licencia y la versión se comprueban al fijarla en `Directory.Packages.props` |
| `src/Server/Shared/DeviceCloud.OutboundHttp` (nuevo) | Política de destinos salientes y conector protegido de ADR-0038 | Extraído de Notifications (0402); lo usan `Adapters.Notifications.Http` y `Adapters.Replication.S3`. Sin referencias a módulos **(decisión local)** |
| En memoria (tests) | `IReplicationTarget` e `IReplicaReader` de referencia con capacidad `Readback` | `tests/Contracts` |

## 7. Formato remoto (versión 1)

ADR-0044 con los nombres fijados aquí **(decisión local)**:

```
<contenedor del proveedor>/<prefijo>/
  replica.json                # marcador en claro, sin secretos
  keycheck                    # objeto cifrado (tipo keycheck) con el identificador del Destino: valida la clave
  b/<hh>/<hmac>               # CAS cifrado: un objeto por Blob; <hmac> = HMAC-SHA256(clave de nombres, sha256) en hex
  m/<seq:012>-<runId>         # segmento cifrado del manifiesto (diario)
  s/<seq:012>-<runId>         # instantánea cifrada del manifiesto completo
  c/<seq:012>-<runId>         # confirmación cifrada; la última es la de <seq> mayor
  d/<runId>                   # volcado cifrado (solo vínculos de servidor completo)
  t/<aleatorio>               # objetos del test de conexión (se borran en el acto)
```

**Marcador** (`replica.json`, JSON estricto, ≤ 64 KiB):

```json
{ "format": "devicecloud-replica", "formatVersion": 1, "instanceId": "…", "targetId": "…",
  "registrationId": "…", "keyId": 1, "keyCheck": "<hex de 16 bytes>",
  "previousRegistrations": [{"registrationId": "…", "untilSeq": 41}],
  "cipher": "aes-256-gcm-chunked-v1", "createdAt": "2026-11-23T10:00:00Z", "updatedAt": "…" }
```

Sin nombre del Destino, sin Espacios, sin nada del usuario. `formatVersion` mayor que la admitida → `remote_format_unsupported` y no se escribe nada. `replica.json` y `keycheck` se escriben **al confirmar el kit**, no en el alta: un Destino `PendingKit` que caduca o regenera la clave no deja nada en el proveedor (§8).

**Relevo atómico** (revisión del PR #23): cada confirmación lleva dentro, cifrado, el `registrationId` de quien la escribió. Al tomar el relevo, el marcador pasa el registro anterior a `previousRegistrations` con `untilSeq` = la última confirmación remota en ese momento, y el nuevo registro escribe desde `untilSeq + 1`. Los lectores (reconciliación, restauración, reconstrucción) **solo aceptan** las confirmaciones del registro vigente y las de registros anteriores con `seq ≤ untilSeq`; el resto (las que escribiera un servidor relevado después del relevo) se ignoran y la reconciliación las manda a la papelera remota. Si el test de conexión detecta que el proveedor admite **escrituras condicionales** (`If-None-Match: *`), cada `c/<seq>` se sube condicionada y un `412` (otro escritor ya tiene ese número) termina la Ejecución con `remote_taken_over` sin confirmar.

**Manifiesto**: cada segmento es un JSON por línea comprimido con gzip (`System.IO.Compression`) y cifrado (tipo `meta`), de como mucho `MetadataSegmentMaxRecords` (50 000) registros. Registros: `space`, `node` (con `bindingId`, `parentId`, `kind`, `name`), `version` (`sha256`, `size`, `sourceMTime`, `uploadedAt`, `isCurrent`), `acl` (informativa), `binding` (raíz, ruta en el momento, modo), `trash` (Nodo, Versión u objeto, motivo, `trashedAt`, `purgeAfter`), `revive` y `purge`. Cada registro es una alta, un cambio o una baja; aplicar los segmentos en orden desde la última instantánea da el estado.

**Confirmación** (tipo `commit`): `{seq, registrationId, runId, bindingId?, kind, consistentAt, segments: [...], snapshot?, dump?: {object, sha256, bytes, dumpInfo}, dumpBlobsSegment?, stats}`. Una Ejecución está confirmada en el proveedor cuando existe su `c/` de un registro aceptado.

**Proveedor por detrás**: si al abrir la sesión la última `c/` remota aceptada es **menor** que la última `ReplicaCommit` (objetos borrados o restaurados a mano, otro contenedor), la sesión no escribe, la Ejecución termina `Failed(provider_behind)`, el Destino pasa a `ReconcileRequired` con `ProviderBehindSince`, se publica `ReplicaProviderBehind` y se avisa **solo** con `replica.provider_behind` (un aviso por hecho: `replica.run_failed` excluye ese motivo; auditoría de coherencia, 2026-11-24, I13).

**Instantánea**: cada `SnapshotEveryCommits` (20, **propuesta local**) confirmaciones, o cuando el diario desde la última supera en tamaño a la instantánea, la Ejecución escribe el estado completo en `s/` y su confirmación la referencia. Los segmentos, las **confirmaciones** y la instantánea anteriores a la **penúltima** instantánea van a la papelera remota (siempre queda una instantánea de reserva); así `c/` no crece sin límite y los `LIST` de `c/` empiezan con `start-after` en la última confirmación conocida.

**Volcado**: el anterior va a la papelera remota cuando se confirma uno nuevo (quedan los volcados de los últimos `RemoteTrashDays` días); `ReplicaDumpBlob` protege solo los Blobs del último.

## 8. Cifrado y custodia de la clave

[ADR-0043](../adr/0043-cifrado-de-la-replica-y-custodia-de-la-clave-maestra-del-destino.md): AES-256-GCM por trozos de 1 MiB, clave por objeto con HKDF y sal aleatoria, nonce por contador con marca de último trozo, cabecera y nombre del objeto como datos autenticados, comprobación del SHA-256 al descifrar un Blob, nombres de Blob con HMAC. Detalles **(decisión local)**:
- **Disposición byte a byte** (versión 1, revisión del PR #23):

  | Desplazamiento | Bytes | Campo |
  |---|---|---|
  | 0 | 4 | `DCRE` (ASCII) |
  | 4 | 1 | Versión del formato = `0x01` |
  | 5 | 1 | Tipo: `0x01` blob, `0x02` meta, `0x03` commit, `0x04` dump, `0x05` keycheck |
  | 6 | 4 | `KeyId`, entero sin signo *big-endian* |
  | 10 | 1 | log2 del tamaño de trozo; **solo** se admite `20` (1 MiB) en la versión 1, comprobado **antes** de reservar memoria |
  | 11 | 32 | Sal |
  | 43 | … | Trozos: `cifrado(n bytes) ‖ etiqueta(16)`, con `n` = 1 MiB salvo el último (0 a 1 MiB) |

  Nonce de 12 bytes = número de trozo (8 bytes *big-endian*) ‖ `0x01` si es el último o `0x00` ‖ `00 00 00`. Datos autenticados de cada trozo = los 43 bytes de cabecera ‖ nombre del objeto en UTF-8. Como el último trozo se autentica con su marca y su número, el **número de trozos queda autenticado**: faltar, sobrar o reordenar trozos falla. Cualquier byte **después** del trozo marcado como último es un error (`trailing_data`), no se ignora. Tamaño cifrado = 43 + tamaño en claro + 16 × max(1, ⌈tamaño / 1 MiB⌉) (un objeto vacío tiene un trozo vacío con su etiqueta).
- **Claves derivadas** de la maestra con `HKDF-SHA256` y etiquetas `devicecloud/replica/v1/content/<tipo>` (con la sal del objeto), `…/names` y `…/keycheck` (sin sal).
- **Qué ve el proveedor** (corregido en la revisión del PR #23, U6, riesgo residual aceptado): no ve nombres, rutas, hashes ni contenido, pero el tamaño cifrado delata el tamaño exacto en claro, así que puede **confirmar con alta probabilidad** que la réplica contiene un fichero conocido de tamaño poco común; y como el nombre HMAC es determinista por contenido dentro del Destino, ve la **deduplicación**: que un mismo contenido no se vuelve a subir aunque aparezca en otra Ejecución o en otro vínculo. Sin relleno, por coste (decisión del usuario).
- **Kit** (`text/plain`, UTF-8):

  ```
  Device Cloud · Kit de recuperación de la réplica
  Destino: <nombre>   Proveedor: <host del endpoint>   Contenedor: <contenedor>   Prefijo: <prefijo>
  Instancia: <instanceId>   Destino: <targetId>   Creado: <fecha>
  Clave: DCRK1-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XXXXX-XX-CCCC
  Comprobación: <8 primeros hex de KeyCheck>
  Sin esta clave no se puede leer la réplica. Guárdala fuera del servidor (gestor de contraseñas, papel en un sitio seguro).
  Para reconstruir: devicecloud-server restore-from-replica … --kit-file <este fichero>
  ```

  La clave en Base32 de Crockford: 256 bits = 52 caracteres (los 4 bits sobrantes a cero), en 10 grupos de 5 caracteres y un undécimo de 2, seguidos del bloque `CCCC`: 4 caracteres de suma de control (CRC-32 truncado) que detectan una errata al teclearla. El QR codifica `dcrk1:<clave>:<targetId>:<comprobación>`, nunca credenciales.
- **«Grupo de confirmación»** (revisión del PR #23): el **décimo** grupo de 5 caracteres de la clave, el último completo (no el de la suma de control, que se puede deducir del resto, ni el undécimo, de 2). La PWA lo señala en el kit como «grupo 10».
- **Entrega con el alta** (revisión del PR #23, para no pedir la contraseña dos veces seguidas): la respuesta de `POST /api/replication/targets` (que ya lleva la prueba `replica_key`) **incluye el kit** (texto y QR en SVG) con `Cache-Control: no-store`; es la entrega única. `POST /api/replication/targets/{id}/kit` solo sirve si esa respuesta se perdió y el kit no se ha confirmado: con una prueba `replica_key` **regenera la clave** y entrega el kit nuevo (nunca vuelve a mostrar la anterior), y la PWA dice «Descarta cualquier copia del kit anterior: ya no sirve». `POST …/kit/confirm {group10}` compara en tiempo constante y pasa a `Active` (`400 kit_confirmation_mismatch`; 5 fallos → la clave se regenera, con el mismo mensaje). Sin confirmar no se escribe nada en el proveedor: `replica.json` y `keycheck` se suben al confirmar.
- **«Comprobar mi kit»** (revisión del PR #23): `POST /api/replication/targets/{id}/kit/check {kit}` (sin prueba; límite de 5 por hora y Destino) dice si un kit guardado corresponde a este Destino comparando su comprobación con `KeyCheck` en tiempo constante; no revela nada más. Sirve para revisar las copias guardadas sin que el servidor vuelva a mostrar la clave.
- **Custodia**: la clave y las credenciales, en `ReplicationTargetSecret` protegidas con Data Protection; en memoria, en un `byte[]` fijado que se borra con `CryptographicOperations.ZeroMemory` al terminar cada Ejecución, restauración o lectura. El anillo de Data Protection se configura con un `SetApplicationName` **fijo** (`DeviceCloud`), para que reinstalar o mover el contenedor no deje ilegibles los secretos ([identity.md §18.3](identity.md#183-nombre-de-aplicación-fijo-de-data-protection)).
- **Robo de la base de datos o del host** (corregido en la revisión del PR #23 y resuelto con [Q133](../research/04-handoff-especificador.md#preguntas-abiertas) y [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)):
  - El **volcado** no da la clave (el anillo no viaja).
  - El anillo de Data Protection vive en la misma PostgreSQL, pero **cifrado con un certificado de la instalación**, montado como secreto fuera del volumen de PostgreSQL ([identity.md §19](identity.md#19-cifrado-del-anillo-en-reposo-q133)). Quien robe la base de datos, su volumen o un volcado hecho por otra vía **no** puede descifrar la clave maestra ni las credenciales; lo prueba 0450.
  - **Riesgo residual**: el robo del host entero con el disco sin cifrar (o `root` en el host en marcha) da la base de datos y el certificado juntos. La mitigación es el cifrado del disco del host (LUKS, ADR-0014).
- **Certificado del anillo perdido** (ADR-0046, punto 8; issue 0449):
  - El Host no arranca.
  - `keyring reset --lost-certificate` vacía las tablas del catálogo de exclusiones (salvo contraseñas y bloqueos) y ejecuta los pasos de reinicio.
  - Los Destinos S3 quedan como tras una reconstrucción (`Disabled(server_restored)`, §16) y se **reconectan con credenciales y kit**. Sin el kit, esa réplica ya no se puede leer y hay que crear un Destino nuevo.
  - El certificado nunca va al volcado, al disco de export ni a la réplica ([replication.md §7.2](replication.md#72-cómo)).
- **Nunca** en logs, auditoría, volcado, avisos, MCP ni respuestas salvo la entrega única (con `Cache-Control: no-store`). Los cuerpos de **todas** las peticiones y respuestas que llevan el kit o credenciales (alta, `kit`, `kit/confirm`, `kit/check`, `reconnect`, alta en modo `attach` o `readonly`, cambio de credenciales) se excluyen del registro de peticiones, y la salida `--json` de `restore-from-replica` no los incluye. Un test captura logs y auditoría de una pasada completa (alta, kit, Ejecución, restauración, reconstrucción) y falla si aparece la clave en Base32, en hexadecimal o en Base64, o la clave secreta del proveedor.
- **Catálogo de ADR-0042**: `ReplicationTargetSecret` **excluida** (la fila que ADR-0042 reservaba para E11); `S3TargetSettings.KeyId`, `KeyCheck` y `CredentialsRejectedSince` en la lista de columnas **permitidas** (identificador, comprobación de 128 bits de un HMAC no invertible y fecha; [ADR-0048](../adr/0048-columnas-permitidas-por-modulo-en-el-catalogo-de-secretos-del-volcado.md), criterios C3 y C5); `ReplicaMultipartUpload.Salt` no coincide con los patrones y no es secreta.
- **Rotación**: credenciales del proveedor, sí (`PATCH` con prueba `replica_key` y test de conexión antes de guardar). Clave maestra, **no en sitio** (ADR-0043, punto 9): «Cambiar la clave» en la PWA guía a crear un Destino nuevo con los mismos vínculos y, cuando su primera Ejecución de cada vínculo termine `Completed`, dar de baja el antiguo borrando lo remoto.
- **Clave perdida**: con el servidor vivo, la réplica sigue funcionando (el servidor tiene la clave), pero no se podrá usar sin servidor: la PWA ofrece el mismo camino que la rotación. Sin servidor y sin kit, irrecuperable.

## 9. Casos de uso

Todos exigen **superadmin en Sesión `Pwa`** salvo los de MCP (§19) y los de restauración (`ListReplicaCopies`, `BrowseReplica`, `ListReplicaVersions`, `RequestReplicaRestore`, `GetReplicaRestore`, `CancelReplicaRestore`), que admiten a cualquier usuario en Sesión `Pwa` con las reglas de §16 (`GetReplicaRestore` y `CancelReplicaRestore`, solo quien pidió el trabajo y el superadmin); con otra Sesión, los códigos de [replication.md §6](replication.md#6-casos-de-uso) (`403 superadmin_required`, `403 interactive_session_required`, `403 session_kind_not_allowed`). «Prueba» = `reauthProof` de `POST /api/auth/reauthenticate` con el propósito indicado y `targetId` = el Destino (o un identificador de alta, `draftId`, generado por la PWA al empezar el alta).

| Caso de uso | Entrada | Salida | Errores | Prueba |
|---|---|---|---|---|
| `ListTargetKinds` | - | Descriptores por tipo (§18) | - | - |
| `TestReplicaConnection` | conexión y credenciales, o `targetId` para usar las guardadas | Resultado del test (§9.1) | `invalid_endpoint`, `destination_not_allowed`, `invalid_connection`, `too_many_probes`; con `targetId` y un endpoint, contenedor o prefijo distinto del guardado sin prueba → `403 reauthentication_required` | `replica_key` solo si usa las credenciales guardadas contra otra conexión (revisión del PR #23: si no, bastaría una Sesión robada para mandar las credenciales a otro endpoint) |
| `RegisterReplicaTarget` | nombre, conexión, credenciales, papelera remota, Object Lock (modo), ventana, ancho de banda, `mode: new \| attach \| readonly`, `kit?` (`attach` y `readonly`), `confirmForeign?`, `confirmRemoteAhead?` | `new`: Destino `PendingKit` **con el kit en la respuesta**; `attach`: `Reconciling`; `readonly`: `Active` en solo lectura | los de §4, `target_name_taken`, `replica_prefix_in_use`, `remote_not_empty` (`new` sobre un prefijo con marcador), `remote_not_found` (`attach`/`readonly` sin marcador), `kit_mismatch`, `foreign_replica_not_confirmed`, `remote_ahead_not_confirmed` (`attach`), `object_lock_not_supported`, `object_lock_unavailable`, `too_many_targets` | `replica_key` |
| `IssueKit` / `ConfirmKit` / `CheckKit` | `targetId` (`group10` en la confirmación; `kit` en la comprobación) | Kit nuevo con clave regenerada (si se perdió la respuesta del alta) / `Active` / `{matches}` | `kit_confirmation_mismatch`, `target_not_pending_kit`, `too_many_kit_checks` | `replica_key` en `IssueKit` |
| `UpdateReplicaTarget` | `If-Match`, cambios (nombre, papelera remota, Object Lock, ventana, ancho de banda, verificación; conexión o credenciales) | Destino | `412`, validación; cambiar conexión exige test correcto y que el marcador remoto sea el del Destino (`remote_marker_mismatch`) | `replica_key` si cambia conexión o credenciales, activa Object Lock, cambia su modo o sube `RemoteTrashDays` con Object Lock activo (U1) |
| `DisableTarget` / `EnableTarget` (E10, ampliados) | `targetId` | Destino | `target_requires_reconnect` (al habilitar uno `server_restored`, `remote_taken_over` o `secrets_unreadable`) | - |
| `ReconnectReplicaTarget` | `targetId`, credenciales, kit, `confirmTakeover`, `confirmRemoteAhead?` | `Reconciling` → `Active` | `kit_mismatch` (comprobación distinta), `remote_not_found`, `foreign_replica_not_confirmed`, `remote_ahead_not_confirmed` (U5) | `replica_key` |
| `UnregisterReplicaTarget` | `targetId`, `remote: keep \| delete`, `confirmName` (con `delete`) | `Retired` o `Retiring` | `export_run_active`, `confirm_name_mismatch` | `replica_key` con `delete` |
| `AddBinding` / `UpdateBinding` / `RemoveBinding` / `PauseBinding` / `ResumeBinding` | `targetId`, raíz, modo, pauta, `includeDbDump` | Vínculo | §4; quitar con Ejecución activa → `export_run_active` | `export_dump` si activa el volcado |
| `RequestReplicaRun` | `bindingId` o `targetId` (todos sus vínculos activos), `verifyFull?` | `202` con las Ejecuciones o `RunRequestedAt` | `target_disabled`, `kit_not_confirmed`, `export_run_active`, `too_many_export_runs` | - |
| `RequestReconcile` | `targetId` | `202` | `export_run_active` | - |
| `RequestVerifyRun` (E10, ampliado) | `targetId` | `202` con la Ejecución `Verify` completa y la estimación previa de bytes y peticiones | `target_disabled`, `export_run_active` | - |
| `CancelExportRun`, `ListExportRuns`, `GetExportRun`, `ListExportRunIssues` (E10) | - | También para Ejecuciones de réplica | - | - |
| `ListReplicaCopies` | `nodeId` (Nodo del servidor) | Destinos S3 con copias de ese Nodo y sus Versiones en la réplica (solo nombre del Destino) | `node_not_found` | `read` y `restore` sobre el Nodo |
| `BrowseReplica` / `ListReplicaVersions` | `targetId`, `spaceId?`, `parentNodeId?`, `cursor` / `nodeId` | §16 | `target_not_found`, `replica_node_not_found`, `invalid_cursor` | - |
| `RequestReplicaRestore` | `targetId`, `items[]`, `destinationFolderId` | `202` con el trabajo | `replica_node_not_found` (también sin permiso, regla del `404`), `restore_too_large`, `quota_exceeded`, `node_not_found`, `node_in_trash`, `too_many_restore_jobs` | - |
| `GetReplicaRestore` / `CancelReplicaRestore` | `jobId` | Estado e incidencias | `restore_not_found` (también para quien no lo pidió y no es superadmin: §16, I14) | - |

### 9.1 Test de conexión

En este orden, con `ProbeConnectionTimeout` (30 s) y como mucho `ProbesPerMinute` (6) por superadmin **(propuesta local)**:
1. Política de destinos salientes (§17) y TLS.
2. Hora del servidor contra la cabecera `Date` (desfase de más de 5 min → `clock_skew`).
3. Credenciales y existencia del contenedor (listado de `<prefijo>` con una clave como mucho).
4. `PUT`, `GET` y `DELETE` de `t/<aleatorio>`.
5. Creación y aborto de una subida multiparte.
6. Versionado y configuración de Object Lock del contenedor.
7. **Escrituras condicionales**: `PUT` de `t/<aleatorio>-c` con `If-None-Match: *` dos veces; si la segunda responde `412`, el proveedor las admite (`ConditionalWrites`).
8. **Reglas de ciclo de vida** del contenedor (revisión del PR #23): si alguna expira o mueve a otra clase objetos bajo el prefijo, el test sale `lifecycle_expires_objects` y el alta o el cambio de conexión se **rechaza** (la réplica perdería objetos sin saberlo); si solo aborta subidas multiparte incompletas, es lo recomendado y sale bien. Si el proveedor no deja leerlas, aviso `lifecycle_unknown`.
9. Marcador existente en el prefijo (para `new` debe faltar, para `attach`, `readonly` y reconectar debe estar) y, si está, su última confirmación remota aceptada frente al estado local (`remoteAhead`, U5).

Devuelve `{ok, steps: [{step, status, code?}], objectLock: {supported, enabled, available, defaultRetention?}, versioning, conditionalWrites, lifecycle: {status, rules?}, marker: {present, instanceId?, foreign, lastSeq?, remoteAhead?}, latencyMs}`. Nunca devuelve credenciales ni cuerpos de error del proveedor en bruto (solo un código propio y el código S3).

## 10. Ejecución de réplica

Por **vínculo** (ADR-0044, punto 5). `ReplicaWorker` en `DeviceCloud.Jobs`, como mucho `MaxConcurrentReplicaRuns` (1, **propuesta local**) en la instancia; comparte el `IExportThrottle` de lectura con el export ([replication.md §9.8](replication.md#98-prioridad-y-límites-dos)).

1. **Arranque**: un disparo (§13) crea la Ejecución `Preparing` si el Destino está `Active` en `ReadWrite` con el kit confirmado, el vínculo `Active`, sin otra Ejecución activa en el Destino, dentro de la ventana y, si `ManualRunRequired`, solo si la pidió un humano.
2. **Sesión**: arrendamiento en `ReplicaLease` (inserción o toma de uno caducado; latido cada 60 s; caduca a los `LeaseTtl` 10 min). Lee los secretos (`Missing`/`Unreadable` → `Failed(secrets_unreadable)` y el Destino pasa a `Disabled(secrets_unreadable)`, §3). Lee el marcador: identificador de registro distinto → `Failed(remote_taken_over)`, el Destino pasa a `Disabled(remote_taken_over)`; formato mayor → `Failed(remote_format_unsupported)`. Un `LIST` de `c/` con `start-after` en la última confirmación conocida compara la remota con `ReplicaCommit`: si el proveedor va por delante con una confirmación de este registro (corte entre subir `c/` y confirmar en la base de datos), se aplica antes de seguir; si va **por detrás**, `ReconcileRequired` y no se escribe (§7). Un listado de las subidas multiparte del prefijo aborta las que no estén en `ReplicaMultipartUpload` y tengan más de 24 h.
3. **Inventario**: el de [replication.md §9.3](replication.md#93-ejecución-de-export-en-el-servidor) (instantánea `REPEATABLE READ`, `ExportRunItem`), con la raíz del vínculo y su modo, sin filtro de permisos (superadmin). Con volcado, `pg_dump --snapshot` arranca en la misma transacción y escribe el volcado **cifrado** a un temporal del staging del servidor (`<staging>/replica-dump/<runId>.part`, contado en el espacio del staging y comprobado contra su margen libre antes de empezar); la subida a `d/<runId>` va **después y desacoplada** de `pg_dump`, para que la transacción de la instantánea no dependa de la velocidad del proveedor. El temporal se borra al confirmar o al terminar la Ejecución sin confirmar **(revisión del PR #23)**.
4. **Subida**, en este orden: Versiones actuales, Versiones anteriores (`WithVersions`) y Blobs retenidos (§12). Por cada Blob:
   - `Live` en `ReplicaObject` → nada.
   - `Trashed` → se **revive** (`Live`, sin `PurgeAfter`; con Object Lock, se renueva la retención) sin volver a subirlo.
   - Si no, se lee (`OpenBlobAsync` con `IExportThrottle`), se calcula el SHA-256 mientras se cifra y se sube (§14) con `IReplicaUploadThrottle`. Si el hash no coincide, se aborta esa subida (`blob_hash_mismatch`). Al terminar se registra `Live` (lotes de 100 o 30 s): una caída no lo vuelve a subir.
5. **Lo que sobra**: lo de `ReplicaNode`/`ReplicaVersion` **de este vínculo** que no está en el inventario se marca para la papelera remota con su motivo (`deleted`, `replaced`, `out_of_scope`, `purged_on_server`, `moved`). Un objeto pasa a `Trashed` cuando ninguna Versión viva de **ningún** vínculo del Destino lo referencia y no está en `ReplicaDumpBlob`. Lo movido dentro del vínculo es un cambio de `parentId` o `name` en el manifiesto, sin subir nada.
6. **Metadatos**: los cambios respecto a `ReplicaNode`/`ReplicaVersion`/`ReplicaSpace`/`ReplicaAcl` se escriben en segmentos `m/`.
7. **Confirmación**: con volcado, cuando se han intentado subir todos los Blobs del inventario, se sube `d/<runId>` desde el temporal (los que faltan van en `missingBlobs`, como en E10). Se relee el marcador (relevo) y se sube `c/<seq>` con el `registrationId` dentro y, si el proveedor lo admite, con `If-None-Match: *` (§7). Después, en **una transacción**, se aplican al estado de réplica los cambios de los pasos 5 y 6, se registra `ReplicaCommit`, se reescribe `ReplicaDumpBlob` y se marca la Ejecución. Luego se purga la papelera remota vencida (§11) y, si toca, se escribe una instantánea.
8. **Verificación** (§14) e **informe**; estado final, eventos y auditoría; se libera el arrendamiento y se borra el inventario ([replication.md §9.8](replication.md#98-prioridad-y-límites-dos)).

Una Ejecución `Interrupted` o `Failed` no confirma: los objetos subidos quedan registrados como `Live` (la siguiente no los vuelve a subir) y los segmentos sin confirmación los recoge la reconciliación. El estado del manifiesto en el proveedor y el de la base de datos solo cambian en la confirmación.

## 11. Papelera remota y Object Lock

- **Marcar** (decisión del usuario): lo borrado o purgado en el servidor, lo sustituido con modo `Current` y lo que sale del alcance (vínculo quitado o cambiado) se marca con `TrashedAt` y `PurgeAfter = TrashedAt + RemoteTrashDays` (30 por defecto) en el estado de réplica y en el manifiesto. Lo que vuelve (restaurado en el servidor, vínculo ampliado) se **revive** sin subirlo otra vez.
- **Purgar**: al final de cada Ejecución confirmada y en `PurgeReplicaTrash` (diario, **propuesta local**), los objetos `Trashed` con `PurgeAfter` vencido, que no estén en `ReplicaDumpBlob` ni los referencie una Versión viva, pasan a `Purging` y se borran con `DeleteObjects` en lotes de 1000 (con `Content-MD5` o checksum, o uno a uno si el perfil no lo admite); después se registran `purge` en el manifiesto y se borran las filas. Si el contenedor tiene **versionado** (con o sin Object Lock), se borra **por versión** (`ProviderVersionId`), para no dejar versiones antiguas que el proveedor sigue cobrando.
- **Object Lock** (ADR-0044, punto 8, precisado por la decisión del usuario U1 en la revisión del PR #23; opcional, desactivado por defecto; solo si el test de conexión ve versionado y Object Lock activos en el contenedor, si no `object_lock_not_supported`, y solo si la función está **disponible en esta versión**, U2):
  - **Modo `GOVERNANCE` por defecto**: protege de borrados accidentales y de credenciales sin el permiso de saltarse la retención. La guía (0410) pide que las credenciales del servidor **no** tengan ese permiso; si lo tienen, quien las robe puede borrar.
  - **Modo `COMPLIANCE`** como opción avanzada: nadie puede borrar antes de tiempo, ni el superadmin ni el proveedor; por eso su retención tiene un tope de `ComplianceMaxRetentionDays` (90, **propuesta local**) y la PWA lo explica.
  - Activar Object Lock, cambiar de modo o subir `RemoteTrashDays` con Object Lock activo exige reautenticación `replica_key`. La PWA muestra la **fecha de fin de la retención** de lo subido y avisa del coste (renovaciones y almacenamiento que no se puede liberar antes).
  - **Tope de la retención total** (ADR-0049, D4): con `Compliance`, `RemoteTrashDays + ObjectLockRenewSlack` ≤ `ComplianceMaxRetentionDays` (`RemoteTrashDays` ≤ 83). Si no se cumple, `invalid_replica_settings` con `compliance_retention_too_long`. `Governance` no tiene tope.
  - Cada `PUT` lleva retención en el modo del Destino hasta `ahora + RemoteTrashDays + ObjectLockRenewSlack` (7 días, **propuesta local**). Se guardan `ProviderVersionId` y `RetainUntil`.
  - `RenewObjectLock` (diario) alarga a `ahora + RemoteTrashDays + ObjectLockRenewSlack` la retención de lo que hace falta para recuperar la réplica cuya `RetainUntil` caiga dentro de los próximos `ObjectLockRenewSlack` días: los objetos vivos del CAS, el marcador y `keycheck`, las dos últimas instantáneas `s/`, las confirmaciones `c/` y los segmentos `m/` **desde la última instantánea** y el **último volcado** `d/`. Cada objeto se renueva más o menos una vez por periodo de papelera.
  - Al marcar un objeto para la papelera, su `PurgeAfter` es el mayor entre `TrashedAt + RemoteTrashDays` y su `RetainUntil`. La purga borra **por `ProviderVersionId`**. Si el proveedor la rechaza por retención (relojes distintos), se reintenta al día siguiente.
  - Volver a subir un objeto (corrupto, `Missing`) crea otra versión: la anterior va a `ReplicaStaleVersion` y se borra cuando vence su retención.
  - Garantía (`COMPLIANCE`): nada de lo necesario para recuperar la réplica se puede destruir antes de que pase su papelera remota, tampoco con las credenciales del servidor. Con `GOVERNANCE`, la misma garantía frente a todo el que no tenga el permiso de saltarse la retención. Consecuencias, que la PWA explica: renovar cuesta una petición por objeto y periodo; dar de baja con borrado remoto termina cuando vencen las retenciones.
  - Si un objeto vivo se borra o se sobrescribe a pesar de todo, el lector recupera **la última versión que descifra** con `ListObjectVersions` y la lectura por versión (U2, §16).
  - Activar Object Lock en un Destino con objetos ya subidos aplica la retención desde la siguiente Ejecución y `RenewObjectLock` la pone a los existentes por lotes. Desactivarlo no acorta las retenciones puestas.
- **Disponibilidad** (U2): Object Lock solo se ofrece cuando los casos de Object Lock de la suite de contrato (0411) pasan en verde contra el motor que elija S1. Mientras el motor no lo admita, la función queda apagada en el código (`ObjectLockAvailable = false`, constante de compilación que cambia el issue que deje la suite en verde) y la PWA la muestra como «No disponible en esta versión». No se añade ninguna imagen de pruebas nueva para probarlo.

## 12. Retención en el GC

ADR-0044, punto 6 (decisión del usuario: 14 días, Destino **activo**).
- **Cuándo**: Storage amplía `FileVersionPurged` de forma aditiva con `SpaceId`, `AncestorIds` (los antepasados del Nodo en el momento de la purga, incluido el Nodo raíz del Espacio), `Name` y `WasCurrent` ([storage.md §17.2](storage.md#172-evento-fileversionpurged)), en **todos** los puntos que lo publican. El manejador crea una fila `ReplicaBlobHold` por cada **vínculo** `Active` de un Destino S3 `Active` en `ReadWrite` que la cubre, si el Blob no está `Live` ni `Trashed` en su `ReplicaObject` y si el Destino no supera sus topes. `ExpiresAt = HeldSince + BlobHoldDays` (14).
- **Granularidad por vínculo** (revisión del PR #23, sustituye a la retención por Espacio): un vínculo cubre la Versión si su raíz está en `AncestorIds` (o es servidor completo) **y** su modo la incluía: con `Current`, solo si `WasCurrent`; con `WithVersions`, cualquiera. Así no se retiene nada fuera del alcance de la réplica.
- **`IsHeldAsync` / `FilterHeldAsync`**: un hash está retenido si tiene alguna fila con `ExpiresAt > ahora` de un Destino `Active`. El GC (§6.9 de Storage) cuenta la retención como una referencia en el *mark* y en el recuento bajo bloqueo del *sweep*. Tras liberarse, el Blob necesita aún la gracia completa del GC (7 días) para borrarse.
- **Subida**: la siguiente Ejecución de **ese** vínculo sube el Blob directamente como `Trashed` (motivo `purged_on_server`, `PurgeAfter = ahora + RemoteTrashDays`) con su Versión y su Nodo en el manifiesto. Si el Nodo ya no existe ni está en `ReplicaNode` (un fichero nuevo purgado antes de la primera Ejecución), se anota con el `Name` y los `AncestorIds` del evento bajo su antepasado más cercano que esté en la réplica **(decisión local)**. Después se borra la fila.
- **GC en modo seguro**: si la consulta de retenciones falla, el GC no borra nada en esa pasada ([storage.md §17.1](storage.md#171-retenciones-en-el-gc)). Tras `HoldProviderFailureAlertAfter` (3, **propuesta local**) pasadas seguidas con ese fallo, Storage publica un fallo de mantenimiento (`storage.gc.holds_unavailable`), que llega a los superadmins como aviso del sistema (E9) y aparece en el panel de salud.
- **Topes** (DoS; ajustes de negocio): `MaxHeldBytesPerTarget` (20 GiB) y `MaxHeldBlobsPerTarget` (100 000) por Destino, **propuesta local**. Por encima, la Versión purgada no se retiene, se abre un episodio `HoldCapReachedSince` y se publica `ReplicaBlobsReleased` con motivo `cap`.
- **Liberar**:
  - `ExpireReplicaHolds` (cada hora) borra las vencidas y publica `ReplicaBlobsReleased` (recuento y bytes, motivo `expired`) una vez por pasada y Destino.
  - Deshabilitar, retirar, pausar o quitar el vínculo y los pasos de reinicio tras restaurar liberan en el acto (motivos `target_disabled`, `target_retired`, `binding_removed`, `server_restored`), sin aviso.
  - Todo queda en el panel de salud.
- Un vínculo enorme no agota nada: solo se retiene lo purgado de su alcance, con tope; la subida de Blobs va en flujo, sin temporales; el único temporal es el volcado cifrado, contado en el staging (§10).

## 13. Disparos, pauta, ventana y ancho de banda

- **Pauta por vínculo** (decisión del usuario): `Interval` (cada N horas desde la última Ejecución terminada `Completed` o `CompletedWithErrors`) o `Cron` (zona del vínculo); **diaria por defecto** (`Interval` de 24 h). `ScheduleReplicas` (cada minuto) fija `ScheduleDueSince` al vencer y lanza **una** Ejecución cuando el Destino puede (las ocurrencias perdidas no se acumulan); se limpia al terminar `Completed` o `CompletedWithErrors`.
- **Orden entre vínculos** (revisión del PR #23): cuando hay varios vínculos con la pauta vencida y solo cabe una Ejecución, se elige el de `ScheduleDueSince` **más antiguo** (a igualdad, `Position`), para que ninguno se quede siempre detrás.
- **Espera tras un fallo** (revisión del PR #23): un vínculo cuya Ejecución termina `Failed` o `Interrupted` (salvo `window_closed`, `Cancelled` y `lease_lost`) no se vuelve a lanzar de forma automática hasta `RetryNotBefore = fin + min(15 min × 2^(ConsecutiveFailures − 1), 24 h)` (**propuesta local**); una Ejecución correcta pone `ConsecutiveFailures` a 0. «Ejecutar ahora» no espera.
- **Ejecutar ahora** (PWA o MCP): por vínculo o por Destino (todos sus vínculos activos, en orden de `Position`). `MaxRunOpensPerTargetPerHour` (6) de E10 también vale aquí.
- **Ventana horaria** (opcional, por Destino): fuera de la ventana no se arranca nada (el disparo queda pendiente). Al cerrarse con una Ejecución en curso, se dejan de empezar subidas, se esperan como mucho 2 min las partes en vuelo y la Ejecución acaba `Interrupted(window_closed)`. La siguiente sigue de forma incremental.
- **Ancho de banda** (opcional, por Destino): `IReplicaUploadThrottle`, cubo de fichas por Destino sobre los bytes cifrados que se suben. La **lectura** de Blobs pasa además por el `IExportThrottle` único de la instancia ([replication.md §9.8](replication.md#98-prioridad-y-límites-dos)), que baja a 8 MiB/s mientras haya backups subiendo (decisión del usuario).
- **Atraso**: `DetectReplicaOverdue` (cada hora) marca `OverdueSince` en los vínculos `Active` de Destinos `Active` cuya última Ejecución correcta (o su alta) es anterior a `max(3 × periodo, 48 h)` (**propuesta local**, como los Jobs atrasados de E4; el periodo de un cron es el intervalo entre sus dos próximas ocurrencias) y publica `ReplicaOverdue` una vez por episodio; se cierra con una Ejecución correcta.
- **Tras reconectar** (`ManualRunRequired`): las automáticas no arrancan hasta una Ejecución manual de cada vínculo, que la PWA presenta con el aviso de §15.

## 14. Fallos, reintentos, reanudación y costes

| Caso | Qué pasa |
|---|---|
| **429, 503, `SlowDown`, 500, 502, 504, tiempo agotado, conexión cortada** | Reintento del adaptador (los del SDK, desactivados) con espera exponencial desde 1 s, con *jitter* completo, hasta 5 min; se respeta `Retry-After` (hasta 15 min); como mucho `MaxAttemptsPerRequest` (8). Si la espera acumulada de la Ejecución supera `ThrottleGiveUpAfter` (30 min) → `Interrupted(provider_throttled)`; si se agotan los intentos de una petición por indisponibilidad → `Interrupted(provider_unavailable)`. **Propuestas locales** |
| **Credenciales rechazadas** (`InvalidAccessKeyId`, `SignatureDoesNotMatch`, `AccessDenied` al leer el marcador o al subir) | Sin reintentos: `Failed(credentials_rejected)`, `CredentialsRejectedSince` y evento `ReplicaCredentialsRejected` (aviso). Las automáticas siguen intentándolo según la pauta (como mucho una vez al día mientras dure el episodio, **propuesta local**) por si es transitorio; se cierra con una Ejecución correcta o al cambiar las credenciales |
| **Contenedor inexistente**, **desfase de reloj**, **formato remoto mayor**, **`keycheck` que no descifra** | `Failed` con `container_not_found`, `clock_skew`, `remote_format_unsupported` o `key_mismatch`; aviso |
| **Secretos ilegibles** (anillo de Data Protection perdido o cambiado) | `Failed(secrets_unreadable)`, Destino `Disabled(secrets_unreadable)`, aviso `Critical`; solo sale reconectando con credenciales y kit |
| **Subida multiparte cortada** | Objetos de más de `MultipartThreshold` (64 MiB) en partes de `ChunksPerPart` trozos (16 por defecto; más si el objeto superaría las 10 000 partes), hasta 4 en paralelo. `ReplicaMultipartUpload` guarda el `UploadId`, la sal y las partes hechas. **Solo se reanudan objetos de tipo `blob`**, y siempre con la **misma sal** (invariante con test): la siguiente Ejecución consulta `ListParts`, **relee el Blob entero** para comprobar su SHA-256 (las partes ya subidas se descartan del cálculo cifrado pero no de la comprobación del hash), vuelve a cifrar desde el trozo de la primera parte pendiente y completa. Cualquier otra subida multiparte cortada (volcado, segmentos, instantáneas) se **aborta** y se empieza de nuevo. Una subida reanudada cuyo Blob ya no hace falta se aborta. Al dar de baja un Destino se abortan sus subidas abiertas |
| **Caída del servidor** | `AbandonExportRuns` (E10, cada 5 min) marca `Interrupted(server_restarted)` las Ejecuciones sin latido; el arrendamiento caduca a los 10 min; lo registrado como `Live` no se repite |
| **Arrendamiento perdido** (latido que no se pudo renovar a tiempo) | Se deja de escribir en cuanto se detecta y la Ejecución acaba `Interrupted(lease_lost)` sin confirmar |
| **Idempotencia** | Nombres de objeto deterministas por hash (`PUT` repetido = mismo objeto); confirmaciones con número de secuencia; aplicar un segmento dos veces da el mismo estado; `requestId` en «ejecutar ahora» desde MCP |
| **Costes** | Sin `LIST` ni `HEAD` del CAS completo en una Ejecución normal. Lo que sí hace: 1 `GET` del marcador, 1 `LIST` de `c/` con `start-after`, 1 listado de multipartes, un `PUT` por Blob nuevo (o por parte), 1–N `PUT` de segmentos, 1 `PUT` de confirmación y la verificación (`VerifySampleObjects` `HEAD`, 100; la porción rotatoria; `VerifyDeepSampleObjects` descargas, 5, de como mucho 64 MiB; **propuestas locales**). La reconciliación hace un `LIST` por cada 1000 objetos cada 30 días. El informe cuenta las peticiones por tipo y la PWA estima el coste de una verificación completa (bytes a descargar) antes de lanzarla. La guía (0410) recomienda una regla de ciclo de vida `AbortIncompleteMultipartUpload` en el contenedor |

**Verificación** ([replication.md §9.6](replication.md#96-verificación), adaptada; ampliada en la revisión del PR #23):
- `HEAD` de `VerifySampleObjects` objetos subidos en la Ejecución: tamaño igual a `StoredSize` y, si el perfil devuelve checksum, igual al del contenido cifrado.
- **Porción rotatoria** de objetos antiguos: cada Ejecución hace `HEAD` de `⌈objetos vivos / VerifyRotationDays⌉` objetos siguiendo `VerifyCursor` por nombre, de modo que **todos** se comprueban al menos una vez cada `VerifyRotationDays` (30, **propuesta local**) con la pauta diaria.
- Descarga y descifrado de `VerifyDeepSampleObjects` objetos al azar de todo el Destino (comprueba la cadena entera, incluida la clave); el volcado subido se comprueba con `HEAD`.
- Un `HEAD` que responde **404** marca el objeto `Missing` y fuerza la reconciliación (`ReconcileRequired`) antes de la siguiente Ejecución.
- La **completa** (`RequestVerifyRun`, Ejecución `Verify`) descarga y descifra todo; la PWA muestra antes el volumen.
- Un fallo → `verify_mismatch`, `Corrupt = true` y la siguiente Ejecución lo vuelve a subir.

## 15. Reconciliación, conexión, relevo y baja

- **Reconciliación** (Ejecución `Reconcile`, con arrendamiento): cada `ReconcileEveryDays` (30, **propuesta local**), bajo demanda, al conectar y al reconectar.
  - Lista `b/`: los objetos de `ReplicaObject` que no aparecen pasan a `Missing` (la siguiente Ejecución los vuelve a subir si siguen haciendo falta; si no, se borran del estado).
  - Los objetos remotos desconocidos van a `ReplicaStrayObject` y se borran si siguen desconocidos pasados `RemoteTrashDays`.
  - Lee la última instantánea y los segmentos confirmados (de `c/`) y corrige `ReplicaNode`, `ReplicaVersion`, `ReplicaSpace`, `ReplicaAcl`, `ReplicaCommit` y `ReplicaDumpBlob`.
  - Los segmentos sin confirmación más antiguos que la última confirmación van a la papelera remota.
  - Coste: un `LIST` por cada 1000 objetos más la descarga del manifiesto.
- **Estado perdido tras una restauración** del servidor: las tablas `Replica*` del volcado describen el proveedor en el momento del volcado; la reconexión siempre reconcilia antes de nada.
- **Conectar una réplica existente** (`RegisterReplicaTarget` con `mode: attach`, ADR-0045): el test de conexión encuentra el marcador; el kit se valida contra `keyCheck` y descifrando `keycheck`; si el marcador es de otra instancia hay que confirmarlo (`foreign_replica_not_confirmed`). Se reconcilia desde el manifiesto y los vínculos de la réplica se crean `Detached` (sin raíz aquí, con su ruta de entonces como `DetachedLabel`). Sus Nodos se pueden restaurar (§16). Al quitar uno, lo suyo va a la papelera remota.
- **Conectar en solo lectura** (`mode: readonly`, decisión del usuario U5, revisión del PR #23): el kit se valida igual, pero **no** hay relevo, **no** se escribe el marcador ni nada en el proveedor, **no** hay vínculos activos, Ejecuciones de réplica, retenciones ni purgas; solo reconciliaciones de lectura (sin mandar nada a la papelera remota). Sirve para explorar, restaurar Nodos y hacer **simulacros de recuperación** mientras el servidor original sigue replicando. Pasar a `ReadWrite` es reconectar con relevo.
- **Réplica por delante** (U5): al reconectar o conectar con relevo, si la última confirmación remota aceptada es **posterior** al estado local (a la última `ReplicaCommit`, o al volcado del que se reconstruyó el servidor), tomar la réplica exige `confirmRemoteAhead` (`remote_ahead_not_confirmed` si falta). La PWA lo explica: «Otro servidor sigue escribiendo en esta réplica (última confirmación del {fecha}). Si la tomas, ese servidor dejará de replicar aquí. Si solo quieres consultar o restaurar, conéctala en solo lectura».
- **Relevo** (ADR-0045, punto 4; atómico desde la revisión del PR #23, §7): conectar y reconectar en `ReadWrite` escriben un `registrationId` nuevo en el marcador, pasan el anterior a `previousRegistrations` con su `untilSeq` (tras confirmación si era de otra instancia o de otro registro, y `confirmRemoteAhead` si toca). El servidor anterior falla su siguiente sesión con `remote_taken_over`, deshabilita el Destino, lo audita y avisa (`replica.run_failed`, `Critical`). Una Ejecución del servidor anterior ya en curso puede subir objetos y hasta una confirmación con `seq > untilSeq`, pero los lectores la **ignoran** (no es del registro vigente) y, con escrituras condicionales, ni siquiera puede ocupar un `seq` ya usado; sus objetos quedan como sueltos y la reconciliación los recoge.
- **Deshabilitado** (`by_owner`): no hay Ejecuciones, ni retenciones, ni atraso; lo remoto no cambia. Al habilitar, si pasó más de `ReconcileEveryDays`, reconcilia primero.
- **Baja conservando lo remoto** (por defecto): `Retired`; se borran los secretos y el estado de réplica (no los registros de Ejecuciones). El kit sigue sirviendo para conectar esa réplica desde otro servidor o reconstruir. La PWA recuerda que el proveedor sigue cobrando.
- **Baja borrando lo remoto** (prueba `replica_key` y nombre escrito): `Retiring`; una Ejecución `RemoteDelete` aborta las subidas multiparte abiertas y borra todo el prefijo por lotes (por versión si hay versionado). Con Object Lock, lo retenido se reintenta cada día hasta su vencimiento, y entonces el Destino pasa a `Retired` y se borran los secretos. Las retenciones de Blobs se liberan al pedirla. Un Destino `ReadOnly` solo se da de baja conservando lo remoto (nunca borra lo que no es suyo).

## 16. Restauración

**Nodos sueltos** (decisión del usuario; ADR-0045, punto 5; quién, **U3** de la revisión del PR #23, resuelve [Q132](../research/04-handoff-especificador.md#preguntas-abiertas)):
- **Quién puede restaurar un Nodo de la réplica** (Sesión `Pwa`, autorización normal de E3 con la regla del `404`):
  - **Nodo que sigue existiendo en el servidor** (activo o en su papelera): quien tenga `restore` **y** `read` efectivos sobre él. Para una carpeta, los descendientes que existen en el servidor se filtran como los listados de E5 (sin `read`, se corta el subárbol).
  - **Nodo purgado del servidor** **(decisión local, regla conservadora)**: si en la cadena de Nodos purgados entre él y su antepasado más cercano que **sigue existiendo** no hay ninguna ACE explícita en la ACL del manifiesto (es decir, heredaba los permisos de ese antepasado), vale `restore` y `read` efectivos sobre ese antepasado existente. Si hay alguna ACE explícita en esa cadena, o no queda ningún antepasado existente (Espacio eliminado), **solo el superadmin**. Justificación: sin ACE propia, los permisos que tenía son los que hoy da su antepasado; con una ACE propia ya no se pueden reevaluar con certeza, y la ACL del manifiesto es informativa.
  - **Superadmin**: explora y restaura todo con sus bases en Sesión `Pwa` (ADR-0025), auditado como `storage.superadmin.access` (ADR-0023) agregado por trabajo.
  - **Destino**: `write` sobre la carpeta de destino, cuota del Espacio y del usuario, como cualquier Versión nueva.
- **Encontrar copias**: `ListReplicaCopies(nodeId)` desde el detalle de un fichero o carpeta del servidor (`read` y `restore`): qué Destinos S3 tienen copia y qué Versiones (solo el nombre del Destino, nunca su conexión). Para Nodos purgados, el usuario parte de su carpeta antepasada existente.
- **Explorar**: `BrowseReplica` sobre el estado de réplica (sin peticiones al proveedor): Espacios, carpetas y ficheros con su estado frente al servidor (`present`, `trashed_on_server`, `missing_on_server`) y, si están en la papelera remota, `purgeAfter`. A un usuario solo se le muestran los Nodos que podría restaurar con la regla anterior; el resto no se nombra (regla del `404`). `ListReplicaVersions` da las Versiones de un fichero que hay en la réplica (con `history` además, para las no actuales).
- **Restaurar**: `items` = Nodos (fichero o carpeta, con su subárbol) o Versiones concretas; destino, una carpeta `Active` de un Espacio. Por cada fichero se restaura la **Versión actual en la réplica** (o la indicada) como Versión **nueva**; una carpeta recrea su subárbol bajo el destino. Nombres: los de la réplica, validados con `ValidateName`; si chocan, ` (restaurado)` y ` (restaurado n)` antes de la extensión **(decisión local)**.
- **Trabajo** (`ReplicaRestoreJob`, `ReplicaRestoreWorker`, uno a la vez en la instancia, **propuesta local**), con la principal de quien lo pidió. Un trabajo (solo lo ven y lo cancelan **quien lo pidió** y el **superadmin** en su Sesión `Pwa`; para cualquier otro usuario, `404 restore_not_found`, sin revelar que existe (regla del `404`; auditoría de coherencia, 2026-11-24, I14)), con su informe y sus incidencias; al empezar y en cada lote se **vuelve a autorizar** con la regla anterior (si perdió el permiso, el resto queda `node_not_found`). Por cada contenido:
  1. **Siempre** se descarga y se descifra de la réplica (U3): **nunca** se reutiliza un Blob local por hash, aunque exista. Reutilizarlo convertiría al servidor en un *confused deputy*: daría a quien restaura un contenido local por el mero hecho de conocer su hash, sin pasar por lo que la réplica guarda para esa Versión.
  2. Se guarda con `StoreBlobAsync` a través de un flujo que comprueba el SHA-256 y **falla en la última lectura** si no coincide, de modo que no se confirma nada con otro contenido (si el Blob ya existe en el almacén, `StoreBlobAsync` responde `AlreadyPresent` tras haberlo comprobado).
  3. `EnsureFolderPathAsync` y `CommitVersionAsync` aplican `write` sobre el destino, la cuota del Espacio y del usuario y los conflictos de siempre.
- **Versiones borradas en el proveedor**: si un objeto vivo falta o no descifra y el contenedor tiene versionado, el lector prueba sus versiones (`ListObjectVersions`, de la más reciente a la más antigua) y usa **la última que descifra y da el hash esperado** (U2); si ninguna, incidencia `blob_missing`.
- **Cuota** (reglas existentes): antes de empezar se compara el total con el hueco de las cuotas del destino (`quota_exceeded` si no cabe); durante, el primer `QuotaExceeded` detiene el trabajo con `CompletedWithErrors` y el resto queda sin restaurar en el informe.
- **Límites**: `MaxRestoreBytesPerJob` (200 GiB), `MaxRestoreItemsPerJob` (100 000) y `MaxQueuedRestoreJobs` (5), **propuestas locales**. La descarga pasa por un limitador de lectura del proveedor del Destino (el de subida, compartido) y la escritura por Storage.
- **Auditoría**: `replication.replica.restore.requested` y `.finished` (recuentos); cada Versión creada audita como una subida de Storage con `origin = replica_restore`; con las bases del superadmin, además `storage.superadmin.access`.

**Reconstrucción completa desde la nube** (decisión del usuario; ADR-0045, punto 1). Comando del contenedor, que comparte la tubería de [replication.md §8.1](replication.md#81-comando) a través de un `IRestoreSource` con dos implementaciones (disco y réplica) **(decisión local)**:

```
devicecloud-server restore-from-replica --endpoint <url> --container <contenedor> --prefix <prefijo>
    [--region <r>] [--addressing path|virtual] [--profile <perfil>] [--commit <seq>]
    (--kit-file <ruta> | --kit-stdin) [--dry-run] [--json] [--new-instance-id]
    # credenciales: DEVICECLOUD_REPLICA_ACCESS_KEY_ID, DEVICECLOUD_REPLICA_SECRET_ACCESS_KEY, DEVICECLOUD_REPLICA_SESSION_TOKEN
```

1. **Comprobaciones**: la política de destinos salientes vale también aquí, con la lista permitida de la configuración del contenedor, porque la base de datos está vacía. Después, el marcador; el kit contra `keyCheck` y `keycheck` (`kit_mismatch`); la última confirmación con volcado **de un registro aceptado** (o `--commit`), descifrada; si hay confirmaciones aceptadas **posteriores** a esa (otro servidor sigue escribiendo, U5), el comando lo avisa y, con `--dry-run`, lo pone en el informe con su fecha; la suma del volcado tras descargarlo descifrado a `restore-dump.part` junto a los datos del servidor (la única copia temporal en disco, necesaria para `pg_restore`); y el resto de comprobaciones de [replication.md §8.1](replication.md#81-comando), paso 1.
2. a 3. `pg_restore` y migraciones, como en [replication.md §8.1](replication.md#81-comando).
4. **Blobs**: los de `dumpBlobs` de la confirmación, por nombre HMAC, descargados, descifrados, comprobados e importados con `IStorageDisasterRecovery.ImportBlobAsync`; 4 en paralelo y reanudable. Si un objeto falta o no descifra y hay versionado, se usa la última versión que descifra y da el hash (U2).

La reconstrucción **no escribe nada** en el proveedor: sirve también como **simulacro de recuperación** en un servidor de pruebas sin molestar al original (U5). Lo mismo el volcado descifrado: se borra al terminar.
5. a 7. Lo que falta, pasos de reinicio e informe, como en [replication.md §8.1](replication.md#81-comando). La auditoría `replication.restore.completed` lleva `source = replica`.

Diferencias: el progreso guarda `SourceKind = Replica` y el descriptor (sin secretos); la clave vive solo en memoria del proceso; el kit nunca se acepta por argumento. **Pasos de reinicio de Replication** (amplía el de 0398; issue 0426): los Destinos S3 quedan `Disabled(server_restored)` con `ReconcileRequired` y `ManualRunRequired`; se borran sus arrendamientos, subidas multiparte (se abortarán al reconectar), retenciones y trabajos de restauración (`Failed(server_restored)`). Esto vale igual tras un `restore-from-export`. Guía `docs/setup/recuperacion-desde-replica.md` (la crea 0431).

## 17. Destinos salientes

ADR-0044, punto 9, sobre la política de [notifications.md §8.6](notifications.md#86-destinos-salientes-ssrf), extraída a `DeviceCloud.OutboundHttp` (0402) sin cambiar sus reglas:
- Solo `https` (como en Q121 para los webhooks; un S3 de casa sin TLS no sirve: decisión del usuario en [Q130](../research/04-handoff-especificador.md#preguntas-abiertas)), puerto de la URL o 443, IP literal canónica, sin credenciales en la URL, sin redirecciones, sin proxy.
- DNS resuelto y validado en **cada conexión**, con la conexión abierta contra la IP validada (contra el *DNS rebinding*).
- Públicas, sí. Privadas, CGNAT, ULA y *loopback*, solo con la lista permitida **propia** `Replication:Replica:S3PrivateAllowlist` (ajuste de negocio, el mismo tipo que la de Notifications, que edita el superadmin): un S3 en la red de casa es un Destino legítimo, pero hay que permitirlo de forma explícita. Enlace local, metadatos de nube y reservadas, nunca.
- **Servicios del despliegue, nunca**, ni con la lista permitida: la base de datos y el motor de Blobs propio (replicar al propio almacén no protege de nada) **(decisión local, que aplica U4 de E9)**.
- **Reutilización de conexiones**: a diferencia de los webhooks (B1 de E9), el cliente S3 reutiliza conexiones validadas con `PooledConnectionLifetime` de 5 min, para no pagar un saludo TLS por parte; un cambio de la lista permitida se aplica como mucho a los 5 min **(decisión local)**.
- Bloqueos auditados agregados (`replication.replica.connection.blocked`, con el host y el motivo).
- Los tests de contrato contra el motor local (HTTP en una red de Docker) inyectan un transporte de prueba; la política se prueba aparte con el conector falso de 0328 (§25).

## 18. API REST

Problem Details con `code`; `If-Match` en `PATCH`. Sesión `Pwa` de un superadmin salvo donde se indique (las de restauración, cualquier usuario con las reglas de §16). Las rutas de E10 `/api/exports/targets…` responden `404 target_not_found` a un Destino que no sea `LocalDisk` (§1).

| Método y ruta | Uso |
|---|---|
| `GET /api/replication/target-kinds` | Descriptores: `[{kind: "S3", label, fields: [{name, type: text\|url\|secret\|select\|number\|bool\|time\|timezone, required, options?, min?, max?, help, group}], capabilities, features: {objectLockAvailable}, profiles: [{id, label, defaults, tested: bool, notes}]}]`; `LocalDisk` aparece con `wizard: "export-disk"` (asistente de E10) |
| `POST /api/replication/targets/test-connection` | `{connection, credentials?, targetId?, mode}` → resultado de §9.1; con `targetId` y otra conexión, `reauthProof` |
| `GET /api/replication/targets` | Destinos S3 con estado, modo de acceso, conexión (credenciales enmascaradas), kit confirmado, Object Lock (modo y fin de la retención de lo subido), ventana, ancho de banda, vínculos con su última Ejecución y atraso, retenciones, `version` |
| `POST /api/replication/targets` | Alta (`mode: new \| attach \| readonly`), `reauthProof` (`replica_key`, `targetId` = `draftId`); con `new`, la respuesta incluye el kit (`no-store`) |
| `PATCH /api/replication/targets/{id}` | Cambios (`reauthProof` si toca la conexión, las credenciales u Object Lock, o sube la papelera con Object Lock) |
| `DELETE /api/replication/targets/{id}?remote=keep\|delete` | Baja (`{confirmName, reauthProof}` con `delete`) |
| `POST /api/replication/targets/{id}/kit` · `/kit/confirm` · `/kit/check` | §8 |
| `GET /api/replication/nodes/{nodeId}/copies` | `ListReplicaCopies` (§16), cualquier usuario con `read` y `restore` |
| `POST /api/replication/targets/{id}/disable` · `/enable` · `/reconnect` · `/reconcile` · `/verify` | §9 |
| `POST /api/replication/targets/{id}/runs` | «Ejecutar ahora» de todos los vínculos activos |
| `GET/POST /api/replication/targets/{id}/bindings` · `PATCH/DELETE …/bindings/{bindingId}` · `POST …/bindings/{bindingId}/runs` · `/pause` · `/resume` | Vínculos |
| `GET /api/replication/targets/{id}/browse?spaceId&parentNodeId&cursor` · `…/browse/{nodeId}/versions` | §16 |
| `POST /api/replication/targets/{id}/restores` · `GET /api/replication/restores/{jobId}` (`/issues?cursor`) · `POST …/{jobId}/cancel` | §16 |
| `GET /api/exports/runs/{runId}` (E10) | También Ejecuciones de réplica (mismo informe con `requests` y `bindingId`) |
| `GET /api/admin/health/replication` (E10) | Añade `replicas` (§20) |

**Códigos nuevos**: `invalid_endpoint` (400), `invalid_connection` (400, con `reason`), `invalid_replica_settings` (400), `invalid_binding` (400, con `reasons`), `destination_not_allowed` (400), `replica_prefix_in_use` (409), `remote_not_empty` (409), `remote_not_found` (409), `remote_marker_mismatch` (409), `foreign_replica_not_confirmed` (409), `remote_ahead_not_confirmed` (409), `object_lock_not_supported` (409), `object_lock_unavailable` (409), `lifecycle_expires_objects` (409), `kit_mismatch` (400), `too_many_kit_checks` (429), `kit_confirmation_mismatch` (400), `kit_not_confirmed` (409), `target_not_pending_kit` (409), `target_requires_reconnect` (409), `confirm_name_mismatch` (400), `replica_node_not_found` (404), `restore_not_found` (404), `restore_too_large` (400), `too_many_restore_jobs` (429), `too_many_probes` (429), `binding_not_found` (404), `manual_run_required` (409, solo desde MCP), `target_read_only` (409). Códigos de fin e incidencias: §3.

## 19. MCP y aprobaciones

Decisión del usuario: las **mismas reglas que E10 tras Q128** ([replication.md §11](replication.md#11-mcp-y-aprobaciones), [mcp.md §15](mcp.md#15-ampliaciones-de-e11), [approvals.md §16](approvals.md#16-ampliaciones-de-e11)).
- **Qué ve una IA**: un Destino S3 no `Retired` es visible para una credencial de IA si su dueño es **superadmin** y al menos uno de sus vínculos es **visible**. Un vínculo es visible si su raíz está en el alcance de la credencial (ADR-0035) y le es legible sin bases privilegiadas (ADR-0025). Los vínculos de **servidor completo** y los `Detached` **nunca** son visibles. La unidad es el vínculo porque cada Ejecución es de un vínculo, que es lo que hacía E10 con el Destino entero **(decisión local)**. Del Destino se ven nombre, estado, proveedor (solo el host) y los vínculos visibles; nunca credenciales, prefijo ni kit.
- **Tools nuevas**: `list_replicas` (Destinos y vínculos visibles con su estado, última Ejecución y atraso) y `run_replica` (`bindingId`; sin aprobación, como `run_export`: sube cifrado a un Destino que eligió un humano y no da a la IA acceso a nada nuevo). `list_export_runs` y `get_export_run` aceptan también Ejecuciones de réplica de vínculos visibles.
- **`configure_replication`** (operación `replication.configure`, `ApprovalOnly`, `RequiresReauthentication = true`): operaciones nuevas `add_binding`, `update_binding` y `remove_binding` sobre Destinos S3 existentes, si el dueño es superadmin. Cada raíz tiene que estar en el alcance y serle legible. Servidor completo → `invalid_binding` (`full_server_not_allowed_for_ai`), así que el volcado nunca llega por esta vía (y si llegara, la prueba `export_dump`, como en E10). Crear Destinos S3, cambiar su conexión o credenciales, el kit, reconectar, borrar lo remoto y restaurar **no** existen por MCP: las credenciales y la clave nunca pasan por una IA **(decisión local)**.
- **Restaurar desde la réplica** no se ofrece por MCP **(decisión local: la decisión del usuario la sitúa en la PWA)**.
- **Tools y operaciones de E10** (`list_export_targets`, `list_export_candidates`, `run_export` y `configure_replication` con `register`, `update` o `unregister`): solo `LocalDisk`; un `targetId` S3 → `target_not_found` y los listados no lo incluyen (§1). Un Destino S3 `ReadOnly` no es visible por MCP (no tiene vínculos activos).

## 20. Eventos, auditoría, avisos y panel de salud

**Eventos** (`DeviceCloud.Replication.Contracts`, tras el commit):

| Evento | Datos | Consumidores |
|---|---|---|
| `ReplicaRunFinished` | TargetId, BindingId, RunId, Kind, State, EndReason?, ObjectsUploaded, ErrorCount, FinishedAt | Notifications |
| `ReplicaOverdue` | TargetId, BindingId, OverdueSince, Hours | Notifications |
| `ReplicaCredentialsRejected` | TargetId, Since | Notifications |
| `ReplicaTargetDisabled` | TargetId, Reason{secrets_unreadable\|remote_taken_over}, At | Notifications (aviso `Critical`) |
| `ReplicaProviderBehind` | TargetId, LocalSeq, RemoteSeq, Since | Notifications |
| `ReplicaBlobsReleased` | TargetId, Reason{expired\|cap}, Count, Bytes, At | Notifications |
| `ReplicaTargetRetired` | TargetId | Notifications (cierra episodios) |

Consume además: `FileVersionPurged` (§12), `SpaceDeleted` y `NodePurged` (quita la raíz del vínculo; lo suyo va a la papelera remota en la siguiente Ejecución de mantenimiento del Destino) y `UserDeactivated` (si no queda ningún superadmin activo, nada cambia: los Destinos son de la instancia).

**Avisos** (decisión del usuario; [notifications.md §18](notifications.md#18-ampliaciones-de-e11)): `replica.run_failed` (fallida, con errores o interrumpida salvo `window_closed`; **un aviso por hecho**: excluye los motivos que ya tienen su propio aviso, `remote_taken_over` y `secrets_unreadable` → `replica.target_disabled`, `credentials_rejected` → `replica.credentials_rejected` y `provider_behind` → `replica.provider_behind`; auditoría de coherencia, 2026-11-24, I13, decisión del usuario), `replica.overdue`, `replica.credentials_rejected` y `replica.blobs_released`, a los **superadmins activos**; además (revisión del PR #23) `replica.target_disabled` (`Critical`, secretos ilegibles o relevo) y `replica.provider_behind`, y el aviso del sistema `system.maintenance_failed` con el trabajo `gc_holds_unavailable` (GC en modo seguro, §12). Sin aviso de éxito.

**Auditoría** (`ReplicationAuditActions`):

| Acción | Cuándo |
|---|---|
| `replication.replica.target.registered` / `.attached` / `.updated` / `.disabled` / `.enabled` / `.reconnected` / `.retired` / `.taken_over` | Gestión de Destinos S3 (`Details`: host del endpoint, contenedor, prefijo, perfil, Object Lock, `reauthenticated`; nunca credenciales) |
| `replication.replica.kit.issued` / `.confirmed` / `.regenerated` / `.confirm_failed` | Kit (solo la comprobación de 8 hex, nunca la clave) |
| `replication.replica.binding.added` / `.updated` / `.removed` / `.paused` / `.resumed` | Vínculos (raíz, modo, pauta, volcado) |
| `replication.replica.connection.tested` / `.blocked` | Test de conexión y bloqueos de la política (agregados) |
| `replication.replica.run.started` / `.finished` / `.cancelled` | Ejecuciones de réplica, de reconciliación y de borrado remoto (recuentos y peticiones) |
| `replication.replica.holds.released` | Retenciones liberadas (agregado por pasada) |
| `replication.replica.restore.requested` / `.finished` | Restauración de Nodos (con `asSuperadmin`; si lo es, también `storage.superadmin.access`) |
| `replication.replica.kit.checked` | «Comprobar mi kit» (resultado, sin el kit) |
| `replication.restore.completed` / `.failed` (E10) | Reconstrucción, con `source` |

**Panel de salud** (`GET /api/admin/health/replication`, aditivo): `replicas: [{targetId, name, host, state, accessMode, disabledReason?, kitConfirmed, objectLock: {mode, retainUntilMax?}, credentialsRejectedSince?, providerBehindSince?, lastReconciledAt?, reconcileRequired, holds: {count, bytes, capReachedSince?, releasedLast30Days: {count, bytes}}, bindings: [{bindingId, rootKind, spaceName?, state, lastRun?: {runId, state, endReason?, finishedAt, errorCount}, lastSuccessfulRunAt?, overdueSince?}], dumpStaleSince?}], gcHolds: {status: ok \| safe_mode, failingPasses}`. Sin rutas ni nombres de ficheros; el Espacio de la raíz sí (lo ve un superadmin).

## 21. Ajustes

**Ajustes de negocio** ([settings.md §16](settings.md#16-ampliaciones-de-e11)):

| Clave | Por defecto | Rango | Origen |
|---|---|---|---|
| `Replication:Replica:DefaultRemoteTrashDays` | 30 | 1–3650 | Decisión del usuario (30 días, configurable por Destino) |
| `Replication:Replica:BlobHoldDays` | 14 | 1–90 | Decisión del usuario (14 días); rango: propuesta local |
| `Replication:Replica:MaxHeldBytesPerTarget` | 20 GiB | 1 GiB–10 TiB | Propuesta local |
| `Replication:Replica:MaxHeldBlobsPerTarget` | 100 000 | 100–10 000 000 | Propuesta local |
| `Replication:Replica:DefaultBindingIntervalHours` | 24 | 1–168 | Decisión del usuario (diaria por defecto) |
| `Replication:Replica:DefaultVerifySampleObjects` / `DefaultVerifyDeepSampleObjects` | 100 / 5 | 0–10 000 / 0–100 | Propuesta local |
| `Replication:Replica:DefaultVerifyRotationDays` | 30 | 7–365 | Propuesta local (revisión del PR #23) |
| `Replication:Replica:S3PrivateAllowlist` | vacía | hasta 32 entradas CIDR con puertos | ADR-0044 (tipo de 0315) |

**Configuración** (sección `Replication:Replica`, **propuestas locales**): `MaxS3Targets` (10), `MaxBindingsPerTarget` (50), `PendingKitTimeout` (24 h), `MaxConcurrentReplicaRuns` (1), `LeaseTtl` (10 min), `LeaseHeartbeat` (60 s), `MultipartThreshold` (64 MiB), `ChunksPerPart` (16), `MaxConcurrentParts` (4), `MaxAttemptsPerRequest` (8), `BackoffMax` (5 min), `RetryAfterMax` (15 min), `ThrottleGiveUpAfter` (30 min), `RequestTimeout` (5 min por parte), `ProbeConnectionTimeout` (30 s), `ProbesPerMinute` (6), `MetadataSegmentMaxRecords` (50 000), `SnapshotEveryCommits` (20), `ReconcileEveryDays` (30), `ObjectLockRenewSlack` (7 días), `ComplianceMaxRetentionDays` (90), `HoldProviderFailureAlertAfter` (3 pasadas), `RetryBackoffBase` (15 min) y `RetryBackoffMax` (24 h) por vínculo, `KitChecksPerHour` (5), `PooledConnectionLifetime` (5 min), `MaxRestoreBytesPerJob` (200 GiB), `MaxRestoreItemsPerJob` (100 000), `MaxQueuedRestoreJobs` (5), `DeepVerifyMaxObjectBytes` (64 MiB).

## 22. Perfiles de proveedores (sin probar)

Decisión del usuario: adaptador genérico con perfiles **documentados sin probar**. Cada perfil solo rellena valores por defecto; el test de conexión (§9.1) dice lo que el contenedor admite de verdad. Datos de la documentación pública de cada proveedor, **a comprobar por el usuario** si lo usa; la guía `docs/setup/replica-s3.md` (la crea 0410) los amplía. Todos los perfiles usan `ChecksumMode = WhenRequired` salvo `Aws` (`WhenSupported`), configurable (§6).

| Perfil | Endpoint | Región | Direcciones | Object Lock | Notas |
|---|---|---|---|---|---|
| `Aws` | `https://s3.<región>.amazonaws.com` | La del contenedor | Host virtual | Sí, si el contenedor se creó con él | Sin probar |
| `BackblazeB2` | `https://s3.<región>.backblazeb2.com` | La de la cuenta | Host virtual o ruta | Sí, si el contenedor lo tiene activo | Sin probar |
| `Wasabi` | `https://s3.<región>.wasabisys.com` | La del contenedor | Ruta | Sí, si el contenedor lo tiene activo | Sin probar. Cobra un mínimo de almacenamiento por objeto (90 días según su política pública): una papelera remota más corta no ahorra coste; la PWA lo avisa |
| `CloudflareR2` | `https://<cuenta>.r2.cloudflarestorage.com` | `auto` | Ruta | No por la API de Object Lock de S3 (el test lo dirá) | Sin probar |
| `SeaweedFs` / `RustFs` | El del motor | `us-east-1` | Ruta | Según el motor (lo mide 0411); si no lo admite, Object Lock queda «no disponible en esta versión» (U2) | **Probado** el que elija S1 (a revisar con S1); el otro, informativo. Nunca el motor de Blobs del propio despliegue (§17) |
| `Generic` | El que se indique | La que se indique | Ruta por defecto | Lo dice el test | - |

## 23. Riesgos y casos límite

| Caso | Tratamiento | Dónde |
|---|---|---|
| `ReplicaState` que no coincide con el proveedor (objetos borrados a mano, otro cliente) | Reconciliación cada 30 días, bajo demanda, al conectar y al reconectar; `Missing` se vuelve a subir; desconocidos a `ReplicaStrayObject` | §15; 0424 |
| Estado perdido tras restaurar el servidor | Destinos `Disabled(server_restored)`; reconectar reconcilia y exige una Ejecución manual por vínculo con aviso de lo que irá a la papelera remota | §15, §16; 0426 |
| Dos servidores sobre la misma réplica (original vivo y reconstruido) | Relevo atómico: `registrationId` dentro de cada confirmación, `previousRegistrations` con `untilSeq` en el marcador, lectores que solo aceptan confirmaciones del registro vigente, `If-None-Match: *` en `c/` cuando el proveedor lo admite; `remote_taken_over` | §7, §15; 0417, 0425, 0444 |
| Tomar una réplica en la que otro servidor sigue escribiendo | Confirmación explícita (`remote_ahead_not_confirmed`); modo **solo lectura** para consultar, restaurar y hacer simulacros sin relevo; aviso en `restore-from-replica --dry-run` | §15, §16; 0425, 0426, 0430 |
| Proveedor «por detrás» del estado local | No se escribe, `ReconcileRequired` y aviso `replica.provider_behind` | §7; 0417, 0433 |
| Reglas de ciclo de vida que expiran objetos | El test de conexión las lee y rechaza las que expiran objetos bajo el prefijo; verificación rotatoria con `HEAD`; un 404 fuerza la reconciliación | §9.1, §14; 0410, 0423 |
| Dos Ejecuciones a la vez sobre un Destino | Arrendamiento en la base de datos con latido, índice único de Ejecución activa; `lease_lost` deja de escribir | §10, §14; 0416, 0422 |
| Subida multiparte cortada | `UploadId`, sal y partes en la base de datos; solo se reanudan Blobs, con la misma sal y releyendo el Blob entero para comprobar el hash; el resto se aborta; aborto de las huérfanas de más de 24 h y de las abiertas al dar de baja | §14; 0408, 0427 |
| SDK de AWS contra S3 compatibles (checksums por defecto, ETag que no es MD5) | `WHEN_REQUIRED` por defecto, configurable por perfil; `Content-MD5` o checksum donde la API lo exige; integridad por SHA-256 propio, nunca por ETag | §6; 0407, 0411 |
| Corte entre subir la confirmación y registrarla | `LIST` de `c/` al abrir la sesión; se aplica la confirmación pendiente | §10; 0417 |
| Proveedor que limita (429/503) | Espera exponencial con `Retry-After`, tope por petición y por Ejecución; `Interrupted(provider_throttled)` | §14; 0408, 0445 |
| Costes de `LIST`/`HEAD` | Estado en el servidor; ninguna petición de listado en una Ejecución normal salvo `c/`; reconciliación mensual; recuento de peticiones en el informe | §14; 0416, 0445 |
| Volcado incoherente con los Blobs replicados | Misma instantánea (E10); volcado cifrado a un temporal del staging y subido después, desacoplado de `pg_dump`; confirmación tras intentar todos los Blobs; `ReplicaDumpBlob` protege de la purga | §10, §11; 0419 |
| Rotación de credenciales | `PATCH` con prueba `replica_key` y test de conexión antes de guardar; probar las credenciales guardadas contra otro endpoint también pide la prueba | §8, §9; 0413 |
| Rotación de la clave maestra | No en sitio: Destino nuevo y baja del antiguo con borrado remoto | §8; 0438 |
| Clave maestra perdida | Con servidor: misma salida que la rotación. Sin servidor y sin kit: irrecuperable, documentado | §8; 0405, 0438 |
| Kit en logs, auditoría, volcado o avisos | Entrega única `no-store`; tabla excluida del volcado; test que busca la clave en logs y auditoría | §8; 0405, 0406, 0443 |
| Credenciales en el volcado | `ReplicationTargetSecret` excluida; Data Protection; test del catálogo | §8; 0406 |
| Robo de la base de datos entera, de su volumen o de un volcado ajeno | Anillo cifrado con el certificado de la instalación, fuera del volumen ([Q133](../research/04-handoff-especificador.md#preguntas-abiertas), ADR-0046): no da la clave ni las credenciales | §8, §24; 0450 |
| Robo del host entero con el disco sin cifrar | **Riesgo residual** (ADR-0046, punto 10): base de datos y certificado juntos; cifrado del disco del host (ADR-0014) | §24 |
| Certificado del anillo perdido o equivocado | El Host no arranca y nunca regenera en silencio; `keyring reset --lost-certificate` y reconexión de los Destinos con su kit | §8; 0448, 0449 |
| Anillo de Data Protection perdido o cambiado | `secrets_unreadable`: Destino deshabilitado, aviso `Critical`, reconexión; `SetApplicationName` fijo | §3, §8; 0422, 0405 |
| Superficies de E10 usadas con un Destino S3 | Solo `LocalDisk`: `404 target_not_found` y listados filtrados | §1; 0412, 0434 |
| Destino deshabilitado o retirado | Sin Ejecuciones ni retenciones; remoto intacto (o borrado a petición con prueba) | §15; 0427 |
| Object Lock frente a la papelera y la purga | `GOVERNANCE` por defecto y `COMPLIANCE` como opción avanzada con tope de 90 días; renovación de lo necesario para recuperar (CAS vivo, `m/` desde la última instantánea, último `d/`); `PurgeAfter` = máximo de papelera y retención; borrado por versión; baja con borrado que espera; reautenticación para activarlo o alargarlo | §11; 0409, 0418, 0427, 0413 |
| Object Lock que el motor local no admite | «No disponible en esta versión» hasta que la suite pase en verde; lectura por versión para recuperar la última que descifra | §11, §16; 0409, 0411 |
| Un vínculo enorme agota la retención del GC o el disco | Solo se retiene lo purgado **dentro del alcance del vínculo** (antepasados y modo), con topes por Destino y 14 días; subida de Blobs en flujo; volcado contado en el staging; inventario borrado al terminar | §12; 0415, 0420 |
| GC sin poder consultar las retenciones | Modo seguro (no borra) y, tras 3 pasadas seguidas, aviso del sistema y panel de salud | §12; 0420, 0432, 0433 |
| Retención que caduca sin subirse | Liberada con `ReplicaBlobsReleased`, aviso y panel de salud | §12; 0420, 0433 |
| Ventana horaria corta para una subida grande | Cada Ejecución avanza; lo subido queda `Live`; `window_closed` sin aviso; el atraso avisa si no se completa | §13; 0421 |
| Un vínculo que falla siempre acapara el trabajador | Espera exponencial por vínculo tras un fallo; el siguiente vínculo se elige por la antigüedad de su pauta vencida | §13; 0421 |
| Backups degradados por la réplica | `IExportThrottle` único de la instancia con bajada si hay backups subiendo; límite de subida por Destino | §13; 0421 |
| Endpoint hacia la red de casa o los servicios del despliegue (SSRF) | Política de ADR-0038 con lista permitida propia; servicios del despliegue nunca; DNS por conexión | §17; 0402, 0443 |
| Proveedor que cambia o cambia de sitio objetos | AEAD con el nombre del objeto como dato autenticado, número de trozos autenticado, datos sobrantes rechazados y hash comprobado al descifrar | §8; 0403, 0444 |
| Proveedor que ve qué ficheros tenemos | Nombres HMAC, manifiesto cifrado. **Riesgo residual aceptado** (U6): por el tamaño exacto puede confirmar con alta probabilidad un fichero conocido, y ve la deduplicación; sin relleno | §8; 0403 |
| `server_restored` de E10 sobre los Destinos S3 | Mismos efectos que tras restaurar desde la réplica | §16; 0426 |
| Restaurar Nodos con la cuota llena | Comprobación previa y parada al primer `QuotaExceeded` | §16; 0429 |
| Usuario que restaura lo que no puede leer (*confused deputy*) | `restore` + `read` sobre el Nodo (o su antepasado existente, sin ACE propia en la cadena purgada); reautorización por lote; contenido siempre descargado de la réplica, nunca reutilizado por hash | §16; 0428, 0429, 0444 |
| Blob restaurado corrupto o manipulado | AEAD más comprobación del hash en flujo que falla antes de confirmar; última versión que descifra si hay versionado | §16; 0429, 0444 |
| Fichero nuevo purgado antes de replicarse | Retenido con su nombre y antepasados del evento y subido bajo su antepasado más cercano en la réplica | §12; 0415, 0420 |
| Reloj del servidor desfasado | `clock_skew` en el test y en la Ejecución | §9.1; 0410 |

## 24. Seguridad

| Amenaza | Mitigación |
|---|---|
| Proveedor curioso o comprometido | Cifrado obligatorio de contenido, nombres, rutas y metadatos; nombres de Blob con HMAC. Ve número, tamaño exacto y fechas de los objetos y la deduplicación: con un fichero conocido de tamaño poco común, puede confirmar con alta probabilidad que está (riesgo residual aceptado, U6) |
| Robo del volcado | No da la clave ni las credenciales: el anillo de Data Protection no viaja |
| Robo de la base de datos entera, de su volumen o de un volcado ajeno | **No** da la clave ni las credenciales: el anillo de Data Protection está cifrado con un certificado de la instalación montado como secreto fuera del volumen de PostgreSQL ([Q133](../research/04-handoff-especificador.md#preguntas-abiertas), resuelta; [ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md); prueba en 0450). Corrige el riesgo que ADR-0043 (punto 5) dejaba documentado como provisional |
| Robo del host entero | Con el disco **sin cifrar**, **sí** da la clave y las credenciales, porque la base de datos y el certificado están en el mismo disco (riesgo residual, ADR-0046, punto 10). Mitigación de despliegue: cifrado del disco del host (LUKS, ADR-0014) |
| Sesión `Pwa` robada del superadmin | Reautenticación `replica_key` para crear Destinos, ver el kit, cambiar la conexión, reconectar y borrar lo remoto; `export_dump` para el volcado |
| Credenciales del proveedor robadas | Con Object Lock `COMPLIANCE`, nada se destruye antes de la papelera remota; con `GOVERNANCE`, tampoco si las credenciales no tienen el permiso de saltarse la retención (la guía lo pide); sin Object Lock, el atacante puede borrar la réplica (el servidor sigue teniendo los datos) |
| Usuario que intenta restaurar sin permiso | Regla de §16 con la regla del `404`, reautorización por lote y contenido siempre desde la réplica |
| IA que exfiltra | MCP solo lanza y configura vínculos de raíces en su alcance hacia Destinos ya creados con clave que la IA no conoce; nunca crea Destinos ni ve credenciales |
| SSRF por el endpoint | §17 |
| Réplica manipulada que intenta romper la restauración | Marcador y manifiesto con tamaños acotados y JSON estricto; AEAD; nombres validados al restaurar; rutas solo dentro del destino |
| Servidor relevado que sigue escribiendo | Relevo atómico (§7): sus confirmaciones posteriores al relevo se ignoran y, con escrituras condicionales, no puede ocupar un número ya usado |

## 25. Estrategia de tests (ADR-0017)

| Capa | Qué se prueba | Issues |
|---|---|---|
| Dominio | Estados del Destino S3 y del vínculo, reglas de §4, pauta, espera tras fallos y atraso con reloj falso, papelera remota con Object Lock (modos y tope), retenciones por vínculo con topes | 0399, 0418, 0420, 0421 |
| Cifrado | Vectores conocidos de la disposición byte a byte, ida y vuelta de 0 B a varios GiB en flujo, trozo alterado, reordenado, truncado, sobrante o de otro objeto, tamaño de trozo no admitido, clave errónea, reanudación desde un trozo, nombres HMAC estables | 0403 |
| Contrato | `ReplicationTargetContract` (ampliada con `Readback` y lectura por versión) y la suite S3 contra el motor local de S1 con Testcontainers, con checksums y escrituras condicionales; lo que el motor no admita (Object Lock) se omite con `Skip` explícito y motivo, y queda «no disponible» | 0401, 0411 |
| Aplicación | Permisos (superadmin Pwa, admin, user, Token, OAuthClient, Device), reautenticaciones, kit con el alta y confirmación, `ManualRunRequired`, relevo, solo lectura, superficies de E10 solo `LocalDisk` | 0405, 0412, 0413, 0414, 0425, 0426, 0434 |
| Integración | Motor de réplica con PostgreSQL y el motor S3 local: incremental, papelera, volcado, retenciones y GC, reconciliación, conectar, baja con borrado; fallos inyectados (429, 503, cortes, credenciales) con un manejador HTTP de prueba | 0416–0427, 0445 |
| Restauración | Permisos de usuario (`restore` + `read`, Nodos purgados), contenido siempre desde la réplica, cuota y conflictos; reconstrucción completa desde la réplica, cortada y reanudada, con versiones | 0428, 0429, 0430, 0431 |
| Seguridad | Secretos fuera de logs, auditoría y volcado; SSRF del endpoint (0443). Objetos manipulados, carrera del relevo, matriz de permisos de toda la API con las superficies de E10 (0444) | 0443, 0444 |
| PWA | Playwright: alta con test de conexión, kit y confirmación, vínculos, ejecutar ahora, restaurar, panel de salud | 0446 |
| Arquitectura | Solo `Adapters.Replication.S3` referencia el SDK de AWS en Replication; `DeviceCloud.OutboundHttp` sin módulos; `IStorageIngestion` permitido a Replication | 0400, 0402 |

## 26. Preguntas abiertas y dependencias

| Pregunta | Efecto en E11 |
|---|---|
| [Q129](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (PR #23): `QRCoder` (MIT, SVG) aprobado; licencia y versión se comprueban al fijarla (0405) |
| [Q130](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (PR #23): solo `https` (0402, 0412) |
| [Q131](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (PR #23): discrepancia registrada; la decisión 6 del usuario manda, solo el superadmin configura la réplica; nota en el glosario (0412, 0414) |
| [Q132](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (PR #23, U3; cambia lo aplicado): restaura quien tenga `restore` + `read`; Nodos purgados con la regla conservadora de §16; contenido siempre desde la réplica (0428, 0429, 0440) |
| [Q133](../research/04-handoff-especificador.md#preguntas-abiertas) | **Resuelta** (2026-11-23, decisión del usuario; cambia lo aplicado): el anillo se cifra en reposo con un certificado de la instalación ([ADR-0046](../adr/0046-anillo-de-data-protection-cifrado-con-un-certificado-de-la-instalacion.md)). Se corrigieron §8 y §24 y se ajustaron 0405 y 0443; issues nuevos 0449 (certificado perdido) y 0450 (robo de la base de datos y exclusión del certificado) |

**Spike S1** (0001, 0002, pendientes): la suite S3 (0411) corre contra el motor que elija 0002; mientras no haya decisión, se puede desarrollar contra cualquiera de los dos perfiles del compose, pero 0411 (y 0445, que la reutiliza) no se cierra hasta que 0002 decida. El resto de E11 no depende de S1 más que a través de 0001 (proyecto `tests/Contracts`, ya pedido por E10). Del spike S4, solo 0007, a través de la detección de discos de E10 (0360), de la que depende el inventario (0362). E11 depende de E10 (puerto, motor, volcado, reconstrucción) y de E9 (política de destinos salientes, avisos).
