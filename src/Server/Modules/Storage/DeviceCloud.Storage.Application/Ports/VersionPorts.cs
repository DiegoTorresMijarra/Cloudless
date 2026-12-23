using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>A non-current Version that the retention of the effective policy of its File would purge (<see cref="IFileVersionRepository.ListRetentionCandidatesAsync"/>).</summary>
public sealed record RetentionCandidate(NodeId FileId, FileVersionId VersionId);

/// <summary>What a repeated commit answers: <paramref name="FileName"/> is that of the File now (or when its Version was deleted).</summary>
public sealed record IdempotentVersion(FileVersionId VersionId, NodeId NodeId, string FileName, bool IsCurrent);

/// <summary>Persistence of the Versions of a File (storage.md section 3.1).</summary>
public interface IFileVersionRepository
{
    /// <summary>
    /// Serializes the commits with the same idempotency key until the end of the transaction. Taken before any other lock (storage.md 6.4).
    /// </summary>
    Task LockIdempotencyKeyAsync(string key, CancellationToken ct);

    /// <summary>The Version created with this key, also if it was deleted since.</summary>
    Task<IdempotentVersion?> FindByIdempotencyKeyAsync(string key, CancellationToken ct);

    Task<FileVersion?> GetAsync(FileVersionId id, CancellationToken ct);
    Task<FileVersion?> GetCurrentAsync(NodeId file, CancellationToken ct);

    /// <summary>The current Version of each of <paramref name="nodes"/>, in one query; a Node without one (a folder included) has no entry.</summary>
    Task<IReadOnlyDictionary<NodeId, FileVersion>> GetCurrentManyAsync(IReadOnlyCollection<NodeId> nodes, CancellationToken ct);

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

/// <summary>
/// What one batch of <see cref="IBlobIndex.MarkAsync"/> did. <see cref="Last"/> is the greatest hash it looked at (null if there was nothing left):
/// the next batch continues after it. <see cref="Drift"/> counts the rows whose <c>RefCount</c> was wrong and was corrected.
/// </summary>
public sealed record MarkBatch(BlobHash? Last, int Scanned, int Marked, int Unmarked, int Drift);

/// <summary>Asks the retention providers (<c>IBlobHoldProvider</c>) whether a Blob must be kept; the garbage collector treats a hold as one more reference.</summary>
public delegate Task<bool> BlobHeldCheck(BlobHash hash, CancellationToken ct);

/// <summary>The Blob index of storage.md section 3.1, with the garbage-collection operations of section 6.9 (issue 0063).</summary>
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

    /// <summary>The references recalculated from the Versions (<c>FileVersion.BlobHash</c>) plus the thumbnails that use the Blob as their WebP (<c>Thumbnail.ThumbBlobHash</c>, issue 0066). Never trusts <c>RefCount</c>.</summary>
    Task<long> CountReferencesAsync(BlobHash hash, CancellationToken ct);

    /// <summary>
    /// One batch of the mark phase, inside a transaction: locks up to <paramref name="batchSize"/> <c>Present</c> rows after <paramref name="after"/> in hash order,
    /// recalculates their references, sets <c>OrphanedAt</c> on the unreferenced ones that have none, clears it on the referenced ones and corrects <c>RefCount</c>.
    /// <c>Pending</c> and <c>Deleting</c> rows are never touched. A hold counts as a reference.
    /// </summary>
    Task<MarkBatch> MarkAsync(BlobHash? after, int batchSize, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null);

    /// <summary>Hashes of <c>Present</c> rows with <c>OrphanedAt &lt;= orphanedBefore</c>, in hash order. A hint: <see cref="TryBeginDeleteAsync"/> decides.</summary>
    IAsyncEnumerable<BlobHash> ListSweepCandidatesAsync(DateTimeOffset orphanedBefore, CancellationToken ct);

    /// <summary>
    /// Inside a transaction: locks the row, counts the references again and, only if the row is <c>Present</c>, still orphaned since <paramref name="orphanedBefore"/>,
    /// without references and not held, sets <c>Deleting</c> and <c>DeletingSince</c>. A row found with references is unmarked.
    /// </summary>
    Task<bool> TryBeginDeleteAsync(BlobHash hash, DateTimeOffset orphanedBefore, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null);

    /// <summary>Deletes the <c>Deleting</c> row (idempotent: nothing if it is gone or is not <c>Deleting</c>).</summary>
    Task CompleteDeleteAsync(BlobHash hash, CancellationToken ct);

    /// <summary><c>Deleting</c> rows with <c>DeletingSince &lt;= deletingBefore</c>, whatever put them there (a process died before <see cref="CompleteDeleteAsync"/>).</summary>
    IAsyncEnumerable<BlobHash> ListStalledDeletionsAsync(DateTimeOffset deletingBefore, CancellationToken ct);

    /// <summary><c>Pending</c> rows with <c>ReservedAt &lt;= reservedBefore</c>: the writer fell between the reservation and the confirmation.</summary>
    IAsyncEnumerable<BlobHash> ListAbandonedReservationsAsync(DateTimeOffset reservedBefore, CancellationToken ct);

    /// <summary>Inside a transaction: locks the row and, if it is still <c>Pending</c> and reserved before <paramref name="reservedBefore"/>, sets <c>Deleting</c>.</summary>
    Task<bool> TryBeginDeleteAbandonedAsync(BlobHash hash, DateTimeOffset reservedBefore, DateTimeOffset now, CancellationToken ct);

    /// <summary>Notes (with <c>FirstSeenAt = now</c>, kept if already noted) the hashes that have no row at all in the index, not even <c>Pending</c>. Returns how many were new.</summary>
    Task<int> RecordStraysAsync(IReadOnlyCollection<BlobHash> hashes, DateTimeOffset now, CancellationToken ct);

    /// <summary>The noted stray objects with <c>FirstSeenAt &lt;= seenBefore</c>.</summary>
    IAsyncEnumerable<BlobHash> ListStrayCandidatesAsync(DateTimeOffset seenBefore, CancellationToken ct);

    /// <summary>
    /// Inside a transaction: if the hash is noted since <paramref name="seenBefore"/> and has no row, inserts it as <c>Deleting</c> (atomically) and forgets the note;
    /// if a writer reserved or registered it meanwhile, only forgets the note. True when the caller must delete the object.
    /// </summary>
    Task<bool> TryClaimStrayAsync(BlobHash hash, DateTimeOffset seenBefore, DateTimeOffset now, CancellationToken ct);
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

    /// <summary>
    /// <see cref="TryAddAsync(UsageScope, long, long?, CancellationToken)"/> of a Version that consumes <paramref name="consumedReserved"/> bytes of a reservation (0101): in the same
    /// UPDATE the reserved bytes drop by that amount and only the excess <c>max(delta - consumed, 0)</c> is checked against the quota
    /// (<c>Used + Reserved + excess &lt;= quota</c>, with the reserved bytes still counted: they are taken off only by the consumption itself).
    /// </summary>
    Task<UsageChange> TryAddAsync(UsageScope scope, long delta, long? quota, long consumedReserved, CancellationToken ct);

    /// <summary>
    /// Locks the counters in the order given (level 5 of storage.md 6.4; the caller sorts them: Space first, then users by Id).
    /// With <paramref name="createMissing"/> a counter that does not exist is created first; without it, a missing one is skipped (B4: the Space was deleted).
    /// Needs an open transaction.
    /// </summary>
    Task LockAsync(IReadOnlyList<UsageScope> scopes, bool createMissing, CancellationToken ct);

    /// <summary>Adds <paramref name="delta"/> (negative releases, never below zero) to <c>ReservedBytes</c> of a counter that exists. Call after <see cref="LockAsync"/>.</summary>
    Task AdjustReservedAsync(UsageScope scope, long delta, CancellationToken ct);

    /// <summary>Releases bytes (never below zero).</summary>
    Task<UsageChange> SubtractAsync(UsageScope scope, long delta, CancellationToken ct);

    /// <summary>Stores the last threshold warned (80 or 100) or null. True only if the row changed (conditional UPDATE): publish the event only then (section 2.6).</summary>
    Task<bool> SetWarnedAsync(UsageScope scope, int? threshold, CancellationToken ct);

    /// <summary>Recalculates the counter from the sum of <c>FileVersion.Size</c> and returns the drift it corrected (real minus stored).</summary>
    Task<long> RecomputeAsync(UsageScope scope, CancellationToken ct);

    /// <summary>
    /// Sets <c>ReservedBytes</c> to the sum of <c>RemainingBytes</c> of the Active reservations of the scope and returns the drift it corrected (real minus stored; 0 if the
    /// counter does not exist). Call under the counter lock taken by <see cref="RecomputeAsync"/> (issue 0102, storage.md 6.15).
    /// </summary>
    Task<long> RecomputeReservedAsync(UsageScope scope, CancellationToken ct);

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

/// <summary>
/// Persistence of the quota reservations (storage.md 2.7). Always used after the counters are locked (level 5 bis of section 6.4).
/// </summary>
public interface IQuotaReservationRepository
{
    Task<QuotaReservation?> FindByHolderAsync(ReservationHolder holder, CancellationToken ct);

    /// <summary><c>FOR UPDATE</c>; requires a transaction.</summary>
    Task<QuotaReservation?> LockAsync(QuotaReservationId id, CancellationToken ct);

    /// <summary>A second reservation of the same holder is rejected by the database (<see cref="StorageUniqueViolationException"/>).</summary>
    Task AddAsync(QuotaReservation reservation, CancellationToken ct);

    /// <summary>Persists what changes after creation: remaining bytes, state, expiry and release data.</summary>
    Task UpdateAsync(QuotaReservation reservation, CancellationToken ct);

    IAsyncEnumerable<QuotaReservation> ListExpiredAsync(DateTimeOffset now, CancellationToken ct);
    IAsyncEnumerable<QuotaReservation> ListActiveAsync(ReservationHolderKind kind, DateTimeOffset createdBefore, CancellationToken ct);
    IAsyncEnumerable<QuotaReservation> ListActiveBySpaceAsync(SpaceId space, CancellationToken ct);

    /// <summary>Unlocked read (N15).</summary>
    Task<QuotaReservation?> GetAsync(QuotaReservationId id, CancellationToken ct);

    /// <summary>Sum of <c>RemainingBytes</c> of the Active reservations of the scope.</summary>
    Task<long> SumActiveAsync(UsageScope scope, CancellationToken ct);
}
