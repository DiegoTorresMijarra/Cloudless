using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>The part of the state that a restore uses, in memory.</summary>
internal sealed class RestoreStateFake : IAgentStateStore
{
    public StateOpening Opening => throw new NotSupportedException();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public Dictionary<string, string> Config { get; } = [];
    public List<JobCopy> Jobs { get; } = [];
    public List<IndexEntry> Index { get; } = [];
    public Dictionary<(Guid, int), RestoreItem> Items { get; } = [];

    public Task<string?> GetConfigAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(Config.GetValueOrDefault(key));

    public Task SetConfigAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default)
    {
        lock (Config)
        {
            foreach (var (key, value) in values)
            {
                if (value is null)
                    Config.Remove(key);
                else
                    Config[key] = value;
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<JobCopy>> GetJobCopiesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<JobCopy>>(Jobs);

    public Task<IndexEntry?> GetIndexEntryAsync(
        Guid jobId, string sourceName, string relativePath, CancellationToken cancellationToken = default) =>
        Task.FromResult(Index.SingleOrDefault(e => e.JobId == jobId && e.SourceName == sourceName && e.RelativePath == relativePath));

    public Task SaveIndexEntriesAsync(IReadOnlyList<IndexEntry> entries, CancellationToken cancellationToken = default)
    {
        lock (Index)
        {
            foreach (var entry in entries)
            {
                Index.RemoveAll(e => e.JobId == entry.JobId && e.SourceName == entry.SourceName && e.RelativePath == entry.RelativePath);
                Index.Add(entry);
            }
        }

        return Task.CompletedTask;
    }

    public Task SaveRestoreItemsAsync(IReadOnlyList<RestoreItem> items, CancellationToken cancellationToken = default)
    {
        lock (Items)
        {
            foreach (var item in items)
                Items[(item.CommandId, item.Seq)] = item;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RestoreItem>> GetRestoreItemsAsync(Guid commandId, CancellationToken cancellationToken = default)
    {
        lock (Items)
            return Task.FromResult<IReadOnlyList<RestoreItem>>(
                Items.Values.Where(i => i.CommandId == commandId).OrderBy(i => i.Seq).ToList());
    }

    public Task ReplaceJobCopiesAsync(IReadOnlyList<JobCopy> jobs, string? eTag, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task SaveSourceStateAsync(SourceState source, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<SourceState?> GetSourceStateAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<SourceState>> GetSourceStatesAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RemoveSourceAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task ForgetDeviceAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RenameSourceAsync(Guid jobId, string sourceName, string newSourceName, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<IndexEntry>> GetIndexEntriesAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RemoveIndexEntriesAsync(Guid jobId, string sourceName, IReadOnlyList<string> relativePaths, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task MarkSeenAsync(Guid jobId, string sourceName, IReadOnlyList<string> relativePaths, Guid scanId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<IndexEntry>> GetDeletionCandidatesAsync(Guid jobId, string sourceName, Guid scanId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task PruneAsync(IReadOnlyCollection<Guid> listedJobIds, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task SaveRunAsync(LocalRun run, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<LocalRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<LocalRun>> GetUnfinishedRunsAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<LocalRun?> GetLatestRunAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task ReplacePendingPlanAsync(Guid jobId, IReadOnlyList<PendingPlanEntry> entries, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<PendingPlanEntry>> GetPendingPlanAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task SaveRunBatchAsync(LocalRunBatch batch, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<LocalRunBatch>> GetRunBatchesAsync(Guid runId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task SaveRunEntriesAsync(IReadOnlyList<LocalRunEntry> entries, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<LocalRunEntry>> GetRunEntriesAsync(Guid runId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task SaveEntryResultsAsync(IReadOnlyList<LocalRunEntry> entries, IReadOnlyList<IndexEntry> indexEntries, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task AddRunIssuesAsync(IReadOnlyList<LocalRunIssue> issues, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<LocalRunIssue>> GetRunIssuesAsync(Guid runId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task AddCommandAsync(LocalCommand command, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<bool> UpdateCommandAsync(LocalCommand command, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<LocalCommand?> GetCommandAsync(Guid commandId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<LocalCommand>> GetCommandsAsync(LocalCommandState state, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Dictionary<string, StatusNote> Notes { get; } = [];

    public Task SaveStatusNoteAsync(StatusNote note, CancellationToken cancellationToken = default)
    {
        lock (Notes)
            Notes[note.Key] = note;
        return Task.CompletedTask;
    }

    public Task RemoveStatusNoteAsync(string key, CancellationToken cancellationToken = default)
    {
        lock (Notes)
            Notes.Remove(key);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StatusNote>> GetStatusNotesAsync(CancellationToken cancellationToken = default)
    {
        lock (Notes)
            return Task.FromResult<IReadOnlyList<StatusNote>>([.. Notes.Values]);
    }

    public Task WriteRestoreOutputAsync(Guid commandId, IEnumerable<string> lines, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task DeleteRestoreOutputsAsync(DateTimeOffset before, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
