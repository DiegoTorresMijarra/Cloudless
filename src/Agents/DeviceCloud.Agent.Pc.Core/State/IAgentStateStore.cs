namespace DeviceCloud.Agent.Pc.Core.State;

/// <summary>
/// The local state of the agent (agente-pc.md 3). It is a port: the engine and the CLI never see the database.
/// Every method that writes several rows does it in one transaction.
/// </summary>
public interface IAgentStateStore : IAsyncDisposable
{
    StateOpening Opening { get; }

    // Configuration. A null value removes the key.
    Task<string?> GetConfigAsync(string key, CancellationToken cancellationToken = default);

    Task SetConfigAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default);

    // Copy of the last job list, replaced as a whole together with its ETag.
    Task ReplaceJobCopiesAsync(IReadOnlyList<JobCopy> jobs, string? eTag, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JobCopy>> GetJobCopiesAsync(CancellationToken cancellationToken = default);

    // Sources. A saved IndexGeneration is never lower than the one of the store.
    Task SaveSourceStateAsync(SourceState source, CancellationToken cancellationToken = default);

    Task<SourceState?> GetSourceStateAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SourceState>> GetSourceStatesAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes a source that is no longer in its job, with its index.</summary>
    Task RemoveSourceAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a renamed source and its index to the new name and, in the same transaction, requires its full plan
    /// (agente-pc.md 4.12).
    /// </summary>
    Task RenameSourceAsync(Guid jobId, string sourceName, string newSourceName, CancellationToken cancellationToken = default);

    // Index.
    Task<IndexEntry?> GetIndexEntryAsync(Guid jobId, string sourceName, string relativePath, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IndexEntry>> GetIndexEntriesAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default);

    Task SaveIndexEntriesAsync(IReadOnlyList<IndexEntry> entries, CancellationToken cancellationToken = default);

    Task RemoveIndexEntriesAsync(Guid jobId, string sourceName, IReadOnlyList<string> relativePaths, CancellationToken cancellationToken = default);

    Task MarkSeenAsync(Guid jobId, string sourceName, IReadOnlyList<string> relativePaths, Guid scanId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Confirmed entries not seen in the scan, only for a source with an established baseline. The other rules of
    /// agente-pc.md 4.7 (delete mode, complete scan, probe, existence check) belong to the engine.
    /// </summary>
    Task<IReadOnlyList<IndexEntry>> GetDeletionCandidatesAsync(Guid jobId, string sourceName, Guid scanId, CancellationToken cancellationToken = default);

    // Runs.
    Task SaveRunAsync(LocalRun run, CancellationToken cancellationToken = default);

    Task<LocalRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalRun>> GetUnfinishedRunsAsync(CancellationToken cancellationToken = default);

    Task<LocalRun?> GetLatestRunAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task ReplacePendingPlanAsync(Guid jobId, IReadOnlyList<PendingPlanEntry> entries, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PendingPlanEntry>> GetPendingPlanAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task SaveRunBatchAsync(LocalRunBatch batch, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalRunBatch>> GetRunBatchesAsync(Guid runId, CancellationToken cancellationToken = default);

    Task SaveRunEntriesAsync(IReadOnlyList<LocalRunEntry> entries, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalRunEntry>> GetRunEntriesAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>Stores the results of entries and their index rows in the same transaction (agente-pc.md 4.9).</summary>
    Task SaveEntryResultsAsync(
        IReadOnlyList<LocalRunEntry> entries,
        IReadOnlyList<IndexEntry> indexEntries,
        CancellationToken cancellationToken = default);

    /// <summary>Keeps at most 1000 issues per run; the rest are dropped.</summary>
    Task AddRunIssuesAsync(IReadOnlyList<LocalRunIssue> issues, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalRunIssue>> GetRunIssuesAsync(Guid runId, CancellationToken cancellationToken = default);

    // Commands of the CLI.
    Task AddCommandAsync(LocalCommand command, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates a command that has not finished; returns false, changing nothing, if it already has. Arguments that
    /// are replaced (the link code) do not stay readable in the database files.
    /// </summary>
    Task<bool> UpdateCommandAsync(LocalCommand command, CancellationToken cancellationToken = default);

    Task<LocalCommand?> GetCommandAsync(Guid commandId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LocalCommand>> GetCommandsAsync(LocalCommandState state, CancellationToken cancellationToken = default);

    Task SaveRestoreItemsAsync(IReadOnlyList<RestoreItem> items, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RestoreItem>> GetRestoreItemsAsync(Guid commandId, CancellationToken cancellationToken = default);

    // Notes for status.
    Task SaveStatusNoteAsync(StatusNote note, CancellationToken cancellationToken = default);

    Task RemoveStatusNoteAsync(string key, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StatusNote>> GetStatusNotesAsync(CancellationToken cancellationToken = default);

    // Retention.

    /// <summary>
    /// Forgets what is not needed any more and gives its space back (agente-pc.md 3.2). Called each time the list of Jobs is received
    /// well, and only then. Finished Runs lose their entries and batches, and each Job keeps its last <see cref="StateRetention.RunsPerJob"/>.
    /// A Job that has not been listed for <see cref="StateRetention.Age"/> and has no unfinished Run loses all its state, and so do the
    /// restores that finished that long ago.
    /// </summary>
    Task PruneAsync(IReadOnlyCollection<Guid> listedJobIds, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Drops what belongs to the Device linked until now: copies of the Jobs, sources, index, runs, plans and notes; and
    /// cancels the pending RunNow and Restore commands.
    /// </summary>
    Task ForgetDeviceAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Leaves in the state folder what a restore order has to say to the command line: a private file that only gets its
    /// name once it is complete.
    /// </summary>
    Task WriteRestoreOutputAsync(Guid commandId, IEnumerable<string> lines, CancellationToken cancellationToken = default);

    /// <summary>Deletes the restore outputs that nobody collected and are older than <paramref name="before"/>.</summary>
    Task DeleteRestoreOutputsAsync(DateTimeOffset before, CancellationToken cancellationToken = default);
}

public static class StateRetention
{
    public const int RunsPerJob = 100;

    public static readonly TimeSpan Age = TimeSpan.FromDays(30);
}
