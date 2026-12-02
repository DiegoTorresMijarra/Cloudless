using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>A non-current Version that the retention of the effective policy of its File would purge (<see cref="IFileVersionRepository.ListRetentionCandidatesAsync"/>).</summary>
public sealed record RetentionCandidate(NodeId FileId, FileVersionId VersionId);

/// <summary>Persistence of the Versions of a File (storage.md section 3.1).</summary>
public interface IFileVersionRepository
{
    Task<FileVersion?> GetAsync(FileVersionId id, CancellationToken ct);
    Task<FileVersion?> GetCurrentAsync(NodeId file, CancellationToken ct);

    /// <summary>Every Version of the File, newest first by the order key of section 2.4 (<c>SourceMTime</c>, <c>UploadedAt</c>, <c>Id</c>).</summary>
    Task<IReadOnlyList<FileVersion>> ListAsync(NodeId file, CancellationToken ct);

    /// <summary>A second <c>IsCurrent</c> Version of the same File is rejected by the database (<see cref="StorageUniqueViolationException"/>).</summary>
    Task AddAsync(FileVersion version, CancellationToken ct);

    /// <summary>Persists <c>IsCurrent</c> and <c>SupersededAt</c>, the only fields that change after creation.</summary>
    Task UpdateAsync(FileVersion version, CancellationToken ct);

    Task DeleteAsync(FileVersionId id, CancellationToken ct);

    /// <summary>
    /// <c>DELETE … WHERE Id</c>: true only if this call removed the row. Whoever frees quota for a Version deletes with this and charges only
    /// what it really deleted (N5 of storage.md 6.14).
    /// </summary>
    Task<bool> TryDeleteAsync(FileVersionId id, CancellationToken ct);

    /// <summary>
    /// One page of the non-current Versions of the active Files that the effective policy of each File (nearest override by <c>NodeClosure</c>,
    /// else the one of its Space) would purge: the rule of <see cref="RetentionEvaluator"/> in SQL, like <see cref="CountRetentionCandidatesAsync"/>.
    /// At most <paramref name="batch"/> Versions, ordered by File and Version, of the Files that come after <paramref name="afterFile"/> in that order
    /// (null: from the start). It is a hint without locks: the caller locks the Files and decides again with the evaluator before it deletes anything.
    /// </summary>
    Task<IReadOnlyList<RetentionCandidate>> ListRetentionCandidatesAsync(DateTimeOffset now, int batch, NodeId? afterFile, CancellationToken ct);

    /// <summary>
    /// How many non-current Versions <paramref name="policy"/> would purge (the rule of <see cref="RetentionEvaluator"/>, computed in SQL) among
    /// the active Files of the subtree of <paramref name="subtreeRoot"/> that inherit their policy from outside it: those with no override on their
    /// path below the root. An override on the root itself does not exclude anything (the caller decides what to do with it). Files in the trash are
    /// not counted. It does not change anything; a move to a stricter place (0053) and a stricter override (0059) use it (section 2.5).
    /// </summary>
    Task<int> CountRetentionCandidatesAsync(NodeId subtreeRoot, VersioningPolicy policy, DateTimeOffset now, CancellationToken ct);
}

public interface INodeVersioningOverrideRepository
{
    Task<NodeVersioningOverride?> GetAsync(NodeId node, CancellationToken ct);

    /// <summary>The policy of the override of the Node itself or, failing that, of its nearest ancestor (by <c>NodeClosure</c>); null if none has one.</summary>
    Task<VersioningPolicy?> FindNearestAsync(NodeId node, CancellationToken ct);

    /// <summary>The override of the Node itself or of its nearest ancestor with one (the Node it comes from is <see cref="NodeVersioningOverride.NodeId"/>); null if none has one.</summary>
    Task<NodeVersioningOverride?> FindNearestOverrideAsync(NodeId node, CancellationToken ct);

    /// <summary>Creates or replaces the override of the Node.</summary>
    Task SetAsync(NodeVersioningOverride value, CancellationToken ct);

    Task RemoveAsync(NodeId node, CancellationToken ct);
}

/// <summary>A row of the Blob index. <see cref="RefCount"/> is kept in the Version's transaction but the garbage collector does not trust it.</summary>
public sealed record BlobRecord(
    BlobHash Hash,
    long Size,
    DateTimeOffset ReservedAt,
    DateTimeOffset? StoredAt,
    long RefCount,
    BlobState State,
    DateTimeOffset? OrphanedAt,
    DateTimeOffset? DeletingSince);

/// <summary>Result of <see cref="IBlobIndex.ReserveAsync"/>.</summary>
public enum BlobReservation
{
    /// <summary>The row is <c>Pending</c>: the caller uploads the content.</summary>
    Reserved,

    /// <summary>The Blob is already <c>Present</c>: no upload needed.</summary>
    AlreadyPresent,

    /// <summary>The garbage collector is deleting it: retry later.</summary>
    Unavailable,
}

/// <summary>Result of <see cref="IBlobIndex.ConfirmAsync"/>.</summary>
public enum BlobConfirmation
{
    Confirmed,

    /// <summary>No row or <c>Deleting</c>: nothing is inserted; the caller retries from the reservation.</summary>
    Unavailable,
}

/// <summary>The Blob index of storage.md section 3.1 without the garbage-collection operations (issue 0063).</summary>
public interface IBlobIndex
{
    Task<BlobRecord?> GetAsync(BlobHash hash, CancellationToken ct);

    /// <summary>
    /// Before the PUT, with the row locked: no row inserts <c>Pending</c>; <c>Pending</c> renews <c>ReservedAt</c> and takes the new <c>Size</c> (the last reservation wins; the confirmation writes the verified one); <c>Present</c> answers
    /// <see cref="BlobReservation.AlreadyPresent"/> and clears <c>OrphanedAt</c>; <c>Deleting</c> answers <see cref="BlobReservation.Unavailable"/>.
    /// </summary>
    Task<BlobReservation> ReserveAsync(BlobHash hash, long size, DateTimeOffset at, CancellationToken ct);

    /// <summary>
    /// After the PUT, with the row locked: <c>Pending</c> or <c>Present</c> become <c>Present</c> and clear <c>OrphanedAt</c>; no row or <c>Deleting</c> is
    /// <see cref="BlobConfirmation.Unavailable"/>. Never inserts. <paramref name="verifiedSize"/>, when given, is the size of the content that was verified
    /// against the hash: it is written, so a size left by an abandoned reservation never survives the confirmation.
    /// </summary>
    Task<BlobConfirmation> ConfirmAsync(BlobHash hash, DateTimeOffset at, CancellationToken ct, long? verifiedSize = null);

    /// <summary><c>SELECT … FOR UPDATE</c> of the row inside the unit of work; null if there is none.</summary>
    Task<BlobRecord?> LockAsync(BlobHash hash, CancellationToken ct);

    /// <summary>Locks several rows in ascending order of hash (global order of section 6.4). Missing rows are skipped.</summary>
    Task<IReadOnlyList<BlobRecord>> LockManyAsync(IReadOnlyCollection<BlobHash> hashes, CancellationToken ct);

    /// <summary><c>RefCount++</c> and <c>OrphanedAt = null</c>.</summary>
    Task AddReferenceAsync(BlobHash hash, CancellationToken ct);

    /// <summary><c>RefCount--</c> (never below zero).</summary>
    Task RemoveReferenceAsync(BlobHash hash, CancellationToken ct);
}

/// <summary>Usage counters of Spaces and users (storage.md section 2.6).</summary>
public interface IUsageCounterStore
{
    /// <summary>The counter; a scope that never had a change reads as zero bytes.</summary>
    Task<UsageSnapshot> GetAsync(UsageScope scope, CancellationToken ct);

    /// <summary>
    /// One atomic conditional <c>UPDATE</c>: adds <paramref name="delta"/> if <paramref name="quota"/> is null or the new total fits.
    /// A negative delta releases bytes and never fails. Rejected changes leave the counter as it was and return <c>Exceeded</c>.
    /// </summary>
    Task<UsageChange> TryAddAsync(UsageScope scope, long delta, long? quota, CancellationToken ct);

    /// <summary>Releases bytes (never below zero).</summary>
    Task<UsageChange> SubtractAsync(UsageScope scope, long delta, CancellationToken ct);

    /// <summary>Stores the last threshold warned (80 or 100) or null. True only if the row changed (conditional UPDATE): publish the event only then (section 2.6).</summary>
    Task<bool> SetWarnedAsync(UsageScope scope, int? threshold, CancellationToken ct);

    /// <summary>Recalculates the counter from the sum of <c>FileVersion.Size</c> and returns the drift it corrected (real minus stored).</summary>
    Task<long> RecomputeAsync(UsageScope scope, CancellationToken ct);

    /// <summary>Every counter that exists (a scope that was never charged has no row), ordered by type and id; for the recalculation of section 2.6.</summary>
    Task<IReadOnlyList<UsageScope>> ListScopesAsync(CancellationToken ct);
}

public interface IUserQuotaRepository
{
    Task<UserQuota?> GetAsync(UserId user, CancellationToken ct);

    /// <summary>
    /// The quota as <see cref="GetAsync"/> does, but serialized with the other writers of the same user (a transaction-scoped lock, also when the row
    /// does not exist yet) until the end of the unit of work. Call it inside <see cref="IStorageUnitOfWork.ExecuteAsync{T}"/> before <see cref="SetAsync"/>.
    /// </summary>
    Task<UserQuota?> GetForUpdateAsync(UserId user, CancellationToken ct);

    Task SetAsync(UserQuota quota, CancellationToken ct);
    Task RemoveAsync(UserId user, CancellationToken ct);
}
