using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Ports;

public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>Filter and keyset paging of the Runs of a Job (newest first).</summary>
public sealed record RunQuery(string? Cursor = null, int Limit = 50, RunState? State = null);

/// <summary>The result of <see cref="IBackupRunRepository.TryAddAsync"/>: the Run was inserted, or the Job already had an active one.</summary>
public sealed record RunInsertResult(bool Inserted, BackupRun? Existing)
{
    public static RunInsertResult Added { get; } = new(true, null);
    public static RunInsertResult AlreadyActive(BackupRun existing) => new(false, existing);
}

/// <summary>One group of the entries of a Run by kind, state and error code, with the bytes of their <c>Size</c> (issue 0119, the report).</summary>
public sealed record EntryTally(EntryKind Kind, EntryState State, string? ErrorCode, int Count, long Bytes);

public sealed record PlanTotals(int Entries, int Files, int Deletions, long FileBytes);

/// <summary>What the close of the plan compares and reserves (issue 0113): the batches received with the counts they declared, and the bytes of the accepted link and upload entries.</summary>
public sealed record PlanClosingTotals(int Batches, int Entries, int Deletions, long ReservedBytes, int LinkEntries, int LinkedEntries);

public interface IBackupJobRepository
{
    /// <summary>Every non deleted Job of every Device (health panel).</summary>
    Task<IReadOnlyList<BackupJob>> ListAllAsync(CancellationToken ct);
    /// <summary>The Job with its sources, deleted ones included.</summary>
    Task<BackupJob?> GetAsync(BackupJobId id, CancellationToken ct);
    Task<IReadOnlyList<BackupJob>> ListByDeviceAsync(DeviceId device, bool includeDeleted, CancellationToken ct);
    Task<IReadOnlyList<BackupJob>> ListByOwnerAsync(UserId owner, CancellationToken ct);
    /// <summary>Whether another non-deleted Job of the Device root already has a source with this normalized name.</summary>
    Task<bool> SourceNameTakenAsync(DeviceId device, NodeId deviceRoot, string normalizedName, BackupJobId? except, CancellationToken ct);
    Task<int> CountActiveByDeviceAsync(DeviceId device, CancellationToken ct);
    Task AddAsync(BackupJob job, CancellationToken ct);
    /// <summary>Saves the Job and its sources, checking the <c>RowVersion</c> read (optimistic concurrency).</summary>
    Task UpdateAsync(BackupJob job, CancellationToken ct);
    IAsyncEnumerable<BackupJob> ListOverdueCandidatesAsync(DateTimeOffset now, CancellationToken ct);
}

public interface IBackupRunRepository
{
    /// <summary>The newest Run of each of <paramref name="jobs"/> that has one, in a single query (health panel).</summary>
    Task<IReadOnlyList<BackupRun>> ListLatestByJobsAsync(IReadOnlyCollection<BackupJobId> jobs, CancellationToken ct);
    Task<BackupRun?> GetAsync(BackupRunId id, CancellationToken ct);
    /// <summary><c>SELECT ... FOR UPDATE</c>; needs a transaction.</summary>
    Task<BackupRun?> LockAsync(BackupRunId id, CancellationToken ct);
    Task<BackupRun?> FindActiveByJobAsync(BackupJobId job, CancellationToken ct);
    Task<RunInsertResult> TryAddAsync(BackupRun run, CancellationToken ct);
    Task<int> CountStartedSinceAsync(DeviceId device, DateTimeOffset since, CancellationToken ct);
    Task UpdateAsync(BackupRun run, CancellationToken ct);
    Task<Page<BackupRun>> ListByJobAsync(BackupJobId job, RunQuery query, CancellationToken ct);
    IAsyncEnumerable<BackupRun> ListInactiveAsync(DateTimeOffset lastActivityBefore, CancellationToken ct);
    IAsyncEnumerable<BackupRun> ListActiveByDeviceAsync(DeviceId device, CancellationToken ct);
    IAsyncEnumerable<BackupRun> ListActiveByUserAsync(UserId user, CancellationToken ct);
    IAsyncEnumerable<BackupRun> ListActiveDevicesRunsAsync(CancellationToken ct);
    IAsyncEnumerable<BackupRun> ListTerminalWithPendingCleanupAsync(CancellationToken ct);
}

public interface IRunPlanRepository
{
    Task<BackupRunBatch?> GetBatchAsync(BackupRunId run, BatchId batch, CancellationToken ct);
    /// <summary>Inserts the batch and its entries in one round trip.</summary>
    Task AddBatchAsync(BackupRunBatch batch, IReadOnlyList<BackupRunEntry> entries, CancellationToken ct);
    Task<IReadOnlyDictionary<NormalizedKey, BackupRunEntry>> FindByKeysAsync(BackupRunId run, IReadOnlyCollection<NormalizedKey> keys, CancellationToken ct);
    Task<PlanTotals> GetTotalsAsync(BackupRunId run, CancellationToken ct);
    /// <summary>Batches and the sum of their <c>EntryCount</c>/<c>DeletionCount</c>; the sum of <c>ReservedShareBytes</c> of the link and upload entries; the link entries and how many are already linked.</summary>
    Task<PlanClosingTotals> GetClosingTotalsAsync(BackupRunId run, CancellationToken ct);
    Task<IReadOnlyList<BackupRunEntry>> ListByStateAsync(BackupRunId run, EntryState state, int batch, CancellationToken ct);
    /// <summary>The <c>Planned</c> link entries without error after <paramref name="afterSeq"/>, by <c>Seq</c> (issue 0114).</summary>
    Task<IReadOnlyList<BackupRunEntry>> ListLinksAsync(BackupRunId run, long afterSeq, int batch, CancellationToken ct);
    /// <summary>The upload entries with an <c>UploadId</c> that are not finished (Planned or Uploading) after <paramref name="afterSeq"/>, by <c>Seq</c>.</summary>
    Task<IReadOnlyList<BackupRunEntry>> ListPendingUploadsAsync(BackupRunId run, long afterSeq, int limit, CancellationToken ct);
    Task<int> CountPendingUploadsAsync(BackupRunId run, CancellationToken ct);
    /// <summary>The accepted deletions still <c>Planned</c> without error after <paramref name="afterSeq"/>, by <c>Seq</c> (issue 0120).</summary>
    Task<IReadOnlyList<BackupRunEntry>> ListDeletionsAsync(BackupRunId run, long afterSeq, int batch, CancellationToken ct);
    Task<int> CountPendingDeletionsAsync(BackupRunId run, CancellationToken ct);
    /// <summary>The distinct sources of the accepted deletions still <c>Planned</c> (issue 0121).</summary>
    Task<IReadOnlyList<string>> ListDeletionSourcesAsync(BackupRunId run, CancellationToken ct);
    /// <summary>
    /// The Nodes, among <paramref name="nodes"/>, whose deletion entry in <paramref name="origin"/> has its key as a present File
    /// (Unchanged, Linked or Uploaded) in a Run of the same Job started after <paramref name="after"/>: a Device that still has the file
    /// after the retained deletion (issue 0121).
    /// </summary>
    Task<IReadOnlySet<NodeId>> FindSeenByLaterRunsAsync(BackupJobId job, DateTimeOffset after, BackupRunId origin, IReadOnlyCollection<NodeId> nodes, CancellationToken ct);
    Task<BackupRunEntry?> GetEntryAsync(BackupRunId run, EntryId entry, CancellationToken ct);
    Task<BackupRunEntry?> FindByUploadIdAsync(UploadId upload, CancellationToken ct);
    Task UpdateEntriesAsync(IReadOnlyList<BackupRunEntry> entries, CancellationToken ct);
    /// <summary>Adds issues while the Run has fewer than <paramref name="max"/>; returns how many were stored.</summary>
    Task<int> AddIssuesAsync(BackupRunId run, IReadOnlyList<RunIssue> issues, int max, CancellationToken ct);
    /// <summary>The entries of the Run grouped by kind, state and error code.</summary>
    Task<IReadOnlyList<EntryTally>> TallyAsync(BackupRunId run, CancellationToken ct);
    /// <summary>The entries with an error code (Failed, HashMismatch, Skipped) after <paramref name="afterSeq"/>, by <c>Seq</c>.</summary>
    Task<IReadOnlyList<BackupRunEntry>> ListFailedAsync(BackupRunId run, long afterSeq, int limit, CancellationToken ct);
    /// <summary>The stored issues of the Run, by <c>Seq</c>.</summary>
    Task<IReadOnlyList<RunIssue>> ListIssuesAsync(BackupRunId run, CancellationToken ct);
    /// <summary>Deletes batches and entries of the terminal Runs finished before the date; returns the entries removed.</summary>
    Task<int> PurgeEntriesAsync(DateTimeOffset finishedBefore, int batch, CancellationToken ct);
}

public interface IPendingDeletionRepository
{
    Task<PendingDeletion?> GetAsync(PendingDeletionId id, CancellationToken ct);
    Task<PendingDeletion?> LockAsync(PendingDeletionId id, CancellationToken ct);
    /// <summary>The pending mass deletions of the given Jobs, in one query (at most one per Job).</summary>
    Task<IReadOnlyList<PendingDeletion>> ListPendingByJobsAsync(IReadOnlyCollection<BackupJobId> jobs, CancellationToken ct);
    Task<PendingDeletion?> FindPendingByJobAsync(BackupJobId job, CancellationToken ct);
    Task AddAsync(PendingDeletion value, IReadOnlyList<PendingDeletionItem> items, CancellationToken ct);
    Task UpdateAsync(PendingDeletion value, CancellationToken ct);
    Task<IReadOnlyList<PendingDeletionItem>> ListItemsAsync(PendingDeletionId id, int offset, int limit, CancellationToken ct);
    Task<IReadOnlyList<PendingDeletion>> ListByJobAsync(BackupJobId job, CancellationToken ct);
    Task<int> CountItemsAsync(PendingDeletionId id, CancellationToken ct);
    /// <summary>Saves the <c>Outcome</c> of the items.</summary>
    Task UpdateItemsAsync(IReadOnlyList<PendingDeletionItem> items, CancellationToken ct);
    IAsyncEnumerable<PendingDeletion> ListExpiredAsync(DateTimeOffset now, CancellationToken ct);
}

public interface IDeviceBackupStateStore
{
    Task<IReadOnlyList<DeviceBackupState>> ListAsync(CancellationToken ct);
    /// <summary>Writes the last contact of the Device at most once per <paramref name="throttle"/>; returns whether it wrote.</summary>
    Task<bool> TouchAsync(DeviceId device, UserId user, int protocolVersion, AgentInfo? agent, DateTimeOffset now, TimeSpan throttle, CancellationToken ct);

    /// <summary>Records a request rejected for its protocol version, at most once per <paramref name="throttle"/>; the last contact is left alone.</summary>
    Task<bool> RecordRejectionAsync(DeviceId device, UserId user, int? rejectedVersion, AgentInfo? agent, DateTimeOffset now, TimeSpan throttle, CancellationToken ct);
    Task<DeviceBackupState?> GetAsync(DeviceId device, CancellationToken ct);
}

public interface IBackupUnitOfWork
{
    /// <summary>
    /// One PostgreSQL transaction. On <c>40P01</c> or <c>40001</c> it rolls back and runs <paramref name="work"/> again, up to
    /// <c>TransactionRetry.MaxAttempts</c> times; then it throws <see cref="BackupBusyException"/>. Called inside a running unit of work it
    /// just runs the work. The work must not call another module (backup.md 6.14).
    /// </summary>
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
}

/// <summary>The record of each pass of a maintenance job (<c>BackupMaintenanceRun</c>, backup.md 2.1).</summary>
public interface IBackupMaintenanceRuns
{
    Task<BackupMaintenanceRun> BeginAsync(BackupMaintenanceKind kind, DateTimeOffset now, CancellationToken ct);
    Task EndAsync(Guid id, MaintenanceStatus status, string stats, DateTimeOffset now, CancellationToken ct);
    /// <summary>Marks as Failed (<c>interrupted</c>) the Running records of the kind: with the lock held they belong to a process that died.</summary>
    Task<int> CloseOrphansAsync(BackupMaintenanceKind kind, DateTimeOffset now, CancellationToken ct);
    /// <summary>The latest records (newest first), of one kind or of all, at most <paramref name="perKind"/> of each kind.</summary>
    Task<IReadOnlyList<BackupMaintenanceRun>> ListLatestAsync(BackupMaintenanceKind? kind, int perKind, CancellationToken ct);
}

public interface IBackupMaintenanceLock
{
    Task<IAsyncDisposable?> TryAcquireAsync(BackupMaintenanceKind kind, CancellationToken ct);
}

/// <summary>The settings of each Device (backup.md 15.1), one row per Device that has been configured at least once.</summary>
public interface IDeviceBackupSettingsStore
{
    Task<DeviceBackupSettings?> GetAsync(DeviceId device, CancellationToken ct);

    /// <summary>
    /// Compare-and-swap on the version: writes <paramref name="next"/> only if the stored version is <paramref name="expectedVersion"/>
    /// (0 means there is no row yet). Returns false when somebody else changed it first.
    /// </summary>
    Task<bool> TrySaveAsync(DeviceBackupSettings next, int expectedVersion, CancellationToken ct);
}

/// <summary>Where the server notes a <c>DeviceCloud-Agent</c> header it could not read.</summary>
public interface IAgentHeaderDiagnostics
{
    void Malformed(Guid deviceId);
    void RejectionNotRecorded(Guid deviceId, Exception exception);
}
