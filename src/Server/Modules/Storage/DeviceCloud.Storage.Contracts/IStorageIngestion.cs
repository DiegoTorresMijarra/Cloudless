using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Storage.Contracts;

/// <summary>Outcome of <see cref="IStorageIngestion.EnsureFolderPathAsync"/> (storage.md 3.3). Busy: the retries of the unit of work ran out; try later.</summary>
public abstract record FolderResult
{
    /// <summary>Every folder of the path exists; <see cref="FolderNodeId"/> is the last one.</summary>
    public sealed record Ok(Guid FolderNodeId) : FolderResult;

    /// <summary>A segment of the path is a <c>File</c>.</summary>
    public sealed record NameConflict : FolderResult;

    public sealed record NodeInTrash : FolderResult;
    public sealed record Denied : FolderResult;
    public sealed record Busy : FolderResult;

    /// <summary>The base Node does not exist or is not a folder, or the path is not valid (forbidden characters, too deep; empty segments are ignored, they are not <c>Invalid</c>). <see cref="Code"/> is the stable error code.</summary>
    public sealed record Invalid(string Code) : FolderResult;
}

/// <summary>Outcome of <see cref="IStorageIngestion.StoreBlobAsync"/> (storage.md 6.5). <c>Unavailable</c> and <c>Busy</c> are retryable.</summary>
public enum BlobStoreResult
{
    /// <summary>The content was uploaded and the Blob is <c>Present</c>.</summary>
    Stored,

    /// <summary>The Blob was already <c>Present</c>: nothing was uploaded.</summary>
    AlreadyPresent,

    /// <summary>The garbage collector is deleting the Blob, or the reservation vanished before the confirmation: retry from the start.</summary>
    Unavailable,

    /// <summary>The retries of the unit of work ran out.</summary>
    Busy,

    /// <summary>The SHA-256 of the content is not the declared hash (<c>hash_mismatch</c>). The Blob is not registered as <c>Present</c>.</summary>
    HashMismatch,
}

/// <summary>A Version to commit under <see cref="ParentNodeId"/> with <see cref="Name"/>. The Blob must have been stored with <see cref="IStorageIngestion.StoreBlobAsync"/>.</summary>
public sealed record CommitVersionRequest(Guid ParentNodeId, string Name, string Sha256, long Size, DateTimeOffset SourceMTime, Guid? DeviceId,
    Guid? QuotaReservationId = null, long ReservedShareBytes = 0);

/// <summary>Reserves <see cref="Bytes"/> of the quota of a Space and of a user for a holder (storage.md 2.7). The holder is unique: asking twice returns the same reservation.</summary>
public sealed record QuotaReservationRequest(string HolderKind, Guid HolderId, Guid SpaceId, Guid UserId, long Bytes, DateTimeOffset ExpiresAt);

/// <summary>What one scope (<c>space</c> or <c>user</c>) lacks: <c>AvailableBytes = quota - used - reserved</c>, never negative.</summary>
public sealed record QuotaShortfall(string Scope, long RequiredBytes, long AvailableBytes, long MissingBytes);

/// <summary>Outcome of <see cref="IStorageIngestion.ReserveQuotaAsync"/>.</summary>
/// <summary>Outcome of <c>ExtendQuotaReservationAsync</c>: <c>Extended</c> (the reservation is active; the expiry never moves back), <c>Released</c> (it is not active; nothing changes) or <c>NotFound</c>.</summary>
public enum QuotaReservationExtendResult
{
    Extended,
    Released,
    NotFound,
}

public abstract record QuotaReservationResult
{
    public sealed record Reserved(Guid ReservationId) : QuotaReservationResult;

    public sealed record Insufficient(IReadOnlyList<QuotaShortfall> Shortfalls) : QuotaReservationResult;

    /// <summary>The holder already had a reservation and it was released: no other is created for it.</summary>
    public sealed record Released : QuotaReservationResult;

    public sealed record SpaceDeleting : QuotaReservationResult;

    public sealed record Busy : QuotaReservationResult;
}

/// <summary>An active reservation, for the reconciliation of the holder (backup.md).</summary>
public sealed record QuotaReservationInfo(Guid ReservationId, string HolderKind, Guid HolderId, Guid SpaceId, Guid UserId, long RemainingBytes,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>Outcome of <see cref="IStorageIngestion.CommitVersionAsync"/> (storage.md 6.5).
/// <c>QuotaExceeded</c> (0056) means the whole commit was undone.</summary>
public abstract record CommitVersionResult
{
    /// <summary>The Version exists. <see cref="IsCurrent"/> is false when it is older than the current one (versioning on).</summary>
    public sealed record Created(Guid VersionId, Guid NodeId, bool IsCurrent) : CommitVersionResult;

    /// <summary>Same Blob as the current Version, or a retry of an existing (Blob, SourceMTime): nothing changed.</summary>
    public sealed record Unchanged : CommitVersionResult;

    /// <summary>Versioning is off and the Version is older than the current one: it was discarded.</summary>
    public sealed record Superseded : CommitVersionResult;

    /// <summary>The Blob is not <c>Present</c> (or is being deleted): store it again and retry.</summary>
    public sealed record BlobUnavailable : CommitVersionResult;

    /// <summary>An active folder or DeviceRoot has that name in the parent.</summary>
    public sealed record NameConflict : CommitVersionResult;

    public sealed record NodeInTrash : CommitVersionResult;

    /// <summary>The Version does not fit in a quota; nothing was created. <see cref="Scope"/> is <c>space</c> or <c>user</c> (storage.md 2.6; <c>507 quota_exceeded</c> in the API).</summary>
    public sealed record QuotaExceeded(string Scope) : CommitVersionResult;

    public sealed record Denied : CommitVersionResult;
    public sealed record Busy : CommitVersionResult;

    /// <summary>The parent does not exist or is a File, the name or the hash are not valid, or the path is too deep. <see cref="Code"/> is the stable error code.</summary>
    public sealed record Invalid(string Code) : CommitVersionResult;
}

/// <summary>Outcome of <see cref="IStorageIngestion.TrashAsync"/> (storage.md 6.7). <c>Busy</c>: the retries of the unit of work ran out; try later.</summary>
public abstract record TrashResult
{
    /// <summary>The Node and its active descendants are in the trash. <see cref="NodeCount"/> includes the trash root.</summary>
    public sealed record Trashed(Guid TrashRootId, int NodeCount) : TrashResult;

    public sealed record NotFound : TrashResult;

    /// <summary>The Node is already in the trash (a concurrent trash got there first). The name of the specification (backup.md C15).</summary>
    public sealed record AlreadyInTrash : TrashResult;

    /// <summary>The root Node of a Space cannot be trashed. An addition of 0061 to the specified results.</summary>
    public sealed record RootNodeImmutable : TrashResult;

    public sealed record Denied : TrashResult;
    public sealed record Busy : TrashResult;
}

/// <summary>Facade of Storage for Ingest and Backup (storage.md 3.3). Each issue adds its members.</summary>
public interface IStorageIngestion
{
    /// <summary>
    /// Creates the missing folders of a relative path (<c>DCIM/Camera/2026</c>, separator <c>/</c>) under <paramref name="baseNodeId"/>. Idempotent.
    /// Each segment is its own short transaction (storage.md 6.14, N2), so folders already created stay if a later segment fails.
    /// </summary>
    Task<FolderResult> EnsureFolderPathAsync(CurrentPrincipal principal, Guid baseNodeId, string relativePath, CancellationToken ct);

    /// <summary>Whether the Blob is <c>Present</c> in the index (a Blob that is <c>Pending</c> or <c>Deleting</c> is not available).</summary>
    Task<bool> IsBlobAvailableAsync(string sha256, CancellationToken ct);

    /// <summary>
    /// Reserves the Blob, uploads <paramref name="content"/> and confirms it (storage.md 6.5). Nothing is uploaded if it is already <c>Present</c>.
    /// The content is verified while it is read: if its SHA-256 is not <paramref name="sha256"/> the result is <see cref="BlobStoreResult.HashMismatch"/>
    /// and the Blob never becomes <c>Present</c> (its <c>Pending</c> reservation expires for the garbage collector).
    /// </summary>
    Task<BlobStoreResult> StoreBlobAsync(string sha256, Stream content, long size, CancellationToken ct);

    /// <summary>
    /// Creates the Version in one transaction that follows the lock order of storage.md 6.4 (Nodes, Blobs, counters). Needs <c>write</c> on the parent.
    /// A File that does not exist is created; if another commit creates it first this one uses it, it never answers <c>NameConflict</c> for that race.
    /// </summary>
    Task<CommitVersionResult> CommitVersionAsync(CurrentPrincipal principal, CommitVersionRequest request, CancellationToken ct);

    /// <summary>The <c>BlobHash</c> of the current Version of the active File with that name under the parent, or null if there is none.</summary>
    Task<string?> GetCurrentHashAsync(Guid parentNodeId, string name, CancellationToken ct);

    /// <summary>
    /// Sends a Node and its subtree to the trash (<c>DeleteMode = propagate</c> of E4, storage.md 6.7). Needs <c>delete</c> on the Node. Takes the
    /// locks of storage.md 6.4 in one transaction, so an upload or a folder created below it at the same time either ends up in the trash with it or
    /// fails with <c>NodeInTrash</c>.
    /// </summary>
    Task<TrashResult> TrashAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct);

    // ---- Quota reservations (0101, storage.md 2.7 and 3.3) ----

    /// <summary>Reserves quota in the Space and the user in one transaction. Idempotent by holder.</summary>
    Task<QuotaReservationResult> ReserveQuotaAsync(QuotaReservationRequest request, CancellationToken ct);

    /// <summary>Moves the expiry forward (never back). A reservation that is not active is left as it is and the result is <c>Released</c>; an unknown id is <c>NotFound</c>.</summary>
    Task<QuotaReservationExtendResult> ExtendQuotaReservationAsync(Guid reservationId, DateTimeOffset expiresAt, CancellationToken ct);

    /// <summary>Releases the reservation of the holder; returns the bytes released (0 if it was not active). Idempotent.</summary>
    Task<long> ReleaseQuotaReservationAsync(string holderKind, Guid holderId, string reason, CancellationToken ct);

    /// <summary>The active reservations of a kind of holder created before an instant.</summary>
    IAsyncEnumerable<QuotaReservationInfo> ListActiveQuotaReservationsAsync(string holderKind, DateTimeOffset createdBefore, CancellationToken ct);
}
