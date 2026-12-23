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

/// <summary>What <c>CommitVersionAsync</c> does when the name is taken in the parent (storage.md section 12.6).</summary>
public enum NamePolicy
{
    /// <summary>A File with that name gets a new Version; a folder is a <c>NameConflict</c>.</summary>
    AddVersion,

    /// <summary>Any active Node with that name is a <c>NameConflict</c> and nothing is written.</summary>
    FailIfExists,

    /// <summary>A new File is created with the first free <c>name (n).ext</c> when the name is taken.</summary>
    CreateWithSuffix,
}

/// <summary>A Version to commit under <see cref="ParentNodeId"/> with <see cref="Name"/>. The Blob must have been stored with <see cref="IStorageIngestion.StoreBlobAsync"/>.</summary>
public sealed record CommitVersionRequest(Guid ParentNodeId, string Name, string Sha256, long Size, DateTimeOffset SourceMTime, Guid? DeviceId,
    Guid? QuotaReservationId = null, long ReservedShareBytes = 0,
    NamePolicy NamePolicy = NamePolicy.AddVersion, bool MakeCurrent = false, string? IdempotencyKey = null);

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
    public sealed record Created(Guid VersionId, Guid NodeId, bool IsCurrent, string? FinalName = null) : CommitVersionResult;

    /// <summary>Same Blob as the current Version, or a retry of an existing (Blob, SourceMTime): nothing changed.</summary>
    public sealed record Unchanged : CommitVersionResult;

    /// <summary>Versioning is off and the Version is older than the current one: it was discarded.</summary>
    public sealed record Superseded : CommitVersionResult;

    /// <summary>The Blob is not <c>Present</c> (or is being deleted): store it again and retry.</summary>
    public sealed record BlobUnavailable : CommitVersionResult;

    /// <summary>An active folder or DeviceRoot has that name in the parent; with <c>FailIfExists</c>, any active Node, and <c>ExistingKind</c> says which.</summary>
    public sealed record NameConflict(string? ExistingKind = null) : CommitVersionResult;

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

/// <summary>Outcome of one path of <see cref="IStorageIngestion.GetCurrentFilesAsync"/> (storage.md 3.3, 0103).</summary>
public abstract record PathLookup
{
    /// <summary>No active Node has that path (also: an empty or invalid path, or a base that does not exist or is in the trash).</summary>
    public sealed record Missing : PathLookup;

    /// <summary>An active File: its Node and the current Version.</summary>
    public sealed record File(Guid NodeId, string Sha256, long Size, DateTimeOffset SourceMTime) : PathLookup;

    /// <summary>An active Node that is not a File; <see cref="Kind"/> is its kind (<c>Folder</c>, <c>DeviceRoot</c>).</summary>
    public sealed record NotAFile(string Kind) : PathLookup;
}

/// <summary>Outcome of <see cref="IStorageIngestion.TrashFileUnderAsync"/> (storage.md 6.7, 0103). The ancestor is checked under the locks.</summary>
public abstract record TrashFileResult
{
    public sealed record Trashed(Guid TrashRootId, int NodeCount) : TrashFileResult;
    public sealed record NotFound : TrashFileResult;
    public sealed record NotAFile : TrashFileResult;

    /// <summary>The File is not (any more) strictly below the ancestor, for instance because it was moved while the call waited for the locks.</summary>
    public sealed record OutsideAncestor : TrashFileResult;

    public sealed record AlreadyInTrash : TrashFileResult;
    public sealed record Denied : TrashFileResult;
    public sealed record Busy : TrashFileResult;
}

/// <summary>Outcome of <see cref="IStorageIngestion.AuthorizeInteractiveUploadAsync"/>.</summary>
public abstract record InteractiveAuthorizationResult
{
    private InteractiveAuthorizationResult() { }

    /// <param name="MaxPathSegments">The deepest relative path an element may have.</param>
    public sealed record Allowed(Guid SpaceId, int MaxPathSegments) : InteractiveAuthorizationResult;

    public sealed record Rejected(string Code) : InteractiveAuthorizationResult;
}

/// <summary>Outcome of <see cref="IStorageIngestion.ValidateName"/> (storage.md 2.3). <see cref="Invalid.Reason"/> is a stable error code.</summary>
public abstract record NameValidationResult
{
    public sealed record Ok(string NormalizedName) : NameValidationResult;
    public sealed record Invalid(string Reason) : NameValidationResult;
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
    /// The result of an earlier commit with this <see cref="CommitVersionRequest.IdempotencyKey"/>, or null if none created a Version. It answers
    /// even if the File is in the trash or the Version was deleted afterwards, so a repeated finalization never brings back what the User deleted.
    /// </summary>
    Task<CommitVersionResult.Created?> FindCommittedVersionAsync(string idempotencyKey, bool makeCurrent, CancellationToken ct);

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

    // ---- Path lookup, linking and scoped trash (0103, storage.md 3.3) ----

    /// <summary>
    /// The current Version of the active Files at paths relative to a base Node, in the order of <paramref name="relativePaths"/> (at most 1000, else
    /// <see cref="ArgumentOutOfRangeException"/>). Names are compared normalized (storage.md 2.3). One query, no locks.
    /// </summary>
    Task<IReadOnlyList<PathLookup>> GetCurrentFilesAsync(Guid baseNodeId, IReadOnlyList<string> relativePaths, CancellationToken ct);

    /// <summary>Whether a <c>link</c> may use the Blob: it is <c>Present</c> and the user uploaded a Version with that hash (current, previous or in the trash).</summary>
    Task<bool> IsBlobLinkableAsync(string sha256, Guid userId, CancellationToken ct);

    /// <summary>
    /// Sends one File to the trash only if it is strictly below the ancestor, checked under the locks of storage.md 6.4 (a File moved out meanwhile is
    /// <see cref="TrashFileResult.OutsideAncestor"/>). Needs <c>delete</c> on the File.
    /// </summary>
    Task<TrashFileResult> TrashFileUnderAsync(CurrentPrincipal principal, Guid fileNodeId, Guid ancestorNodeId, CancellationToken ct);

    /// <summary>The active Files below a Node (any depth), read without locks; 0 if the Node does not exist.</summary>
    Task<long> CountActiveFilesUnderAsync(Guid nodeId, CancellationToken ct);

    /// <summary>Validates a name with the rules of storage.md 2.3 and gives its normalized form.</summary>
    NameValidationResult ValidateName(string name);

    /// <summary>
    /// Authorizes a batch of interactive uploads under a folder (ingest.md 12.3): an existing, active folder or Device root, in a Space that
    /// is not being deleted, with <c>write</c>. Without <c>write</c> nor <c>read</c> the folder does not exist. Denials and Superadmin access are audited.
    /// </summary>
    Task<InteractiveAuthorizationResult> AuthorizeInteractiveUploadAsync(CurrentPrincipal principal, Guid parentNodeId, CancellationToken ct);

    /// <summary>Non-locking quota pre-check of <paramref name="bytes"/> for the Space and the user. Empty when they fit; it reserves nothing.</summary>
    Task<IReadOnlyList<QuotaShortfall>> CheckQuotaAsync(Guid spaceId, Guid userId, long bytes, CancellationToken ct);
}
