using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.State.Sqlite;

public sealed class SqliteStateOptions
{
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Called inside every write transaction just before its commit (tests of a process that dies).</summary>
    public Action? BeforeCommit { get; init; }
}

/// <summary>Local state on SQLite. Skeleton.</summary>
public sealed class SqliteAgentStateStore : IAgentStateStore
{
    public const string DatabaseFileName = "state.db";

    public const int SchemaVersion = 1;

    public StateOpening Opening => StateOpening.Existing;

    public static Task<SqliteAgentStateStore> OpenOwnerAsync(
        LocalPath stateDirectory, SqliteStateOptions? options = null, CancellationToken cancellationToken = default)
        => Task.FromResult(new SqliteAgentStateStore());

    public static Task<SqliteAgentStateStore> OpenClientAsync(
        LocalPath stateDirectory, SqliteStateOptions? options = null, CancellationToken cancellationToken = default)
        => Task.FromResult(new SqliteAgentStateStore());

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public Task<string?> GetConfigAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

    public Task SetConfigAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ReplaceJobCopiesAsync(IReadOnlyList<JobCopy> jobs, string? eTag, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<JobCopy>> GetJobCopiesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<JobCopy>>([]);

    public Task SaveSourceStateAsync(SourceState source, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<SourceState?> GetSourceStateAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default) => Task.FromResult<SourceState?>(null);

    public Task<IReadOnlyList<SourceState>> GetSourceStatesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SourceState>>([]);

    public Task RemoveSourceAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RenameSourceAsync(Guid jobId, string sourceName, string newSourceName, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IndexEntry?> GetIndexEntryAsync(Guid jobId, string sourceName, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult<IndexEntry?>(null);

    public Task<IReadOnlyList<IndexEntry>> GetIndexEntriesAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<IndexEntry>>([]);

    public Task SaveIndexEntriesAsync(IReadOnlyList<IndexEntry> entries, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RemoveIndexEntriesAsync(Guid jobId, string sourceName, IReadOnlyList<string> relativePaths, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task MarkSeenAsync(Guid jobId, string sourceName, IReadOnlyList<string> relativePaths, Guid scanId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<IndexEntry>> GetDeletionCandidatesAsync(Guid jobId, string sourceName, Guid scanId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<IndexEntry>>([]);

    public Task SaveRunAsync(LocalRun run, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<LocalRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default) => Task.FromResult<LocalRun?>(null);

    public Task<IReadOnlyList<LocalRun>> GetUnfinishedRunsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LocalRun>>([]);

    public Task<LocalRun?> GetLatestRunAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.FromResult<LocalRun?>(null);

    public Task ReplacePendingPlanAsync(Guid jobId, IReadOnlyList<PendingPlanEntry> entries, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<PendingPlanEntry>> GetPendingPlanAsync(Guid jobId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PendingPlanEntry>>([]);

    public Task SaveRunBatchAsync(LocalRunBatch batch, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<LocalRunBatch>> GetRunBatchesAsync(Guid runId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LocalRunBatch>>([]);

    public Task SaveRunEntriesAsync(IReadOnlyList<LocalRunEntry> entries, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<LocalRunEntry>> GetRunEntriesAsync(Guid runId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LocalRunEntry>>([]);

    public Task SaveEntryResultsAsync(IReadOnlyList<LocalRunEntry> entries, IReadOnlyList<IndexEntry> indexEntries, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task AddRunIssuesAsync(IReadOnlyList<LocalRunIssue> issues, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<LocalRunIssue>> GetRunIssuesAsync(Guid runId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LocalRunIssue>>([]);

    public Task AddCommandAsync(LocalCommand command, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<bool> UpdateCommandAsync(LocalCommand command, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public Task<LocalCommand?> GetCommandAsync(Guid commandId, CancellationToken cancellationToken = default) => Task.FromResult<LocalCommand?>(null);

    public Task<IReadOnlyList<LocalCommand>> GetCommandsAsync(LocalCommandState state, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LocalCommand>>([]);

    public Task SaveRestoreItemsAsync(IReadOnlyList<RestoreItem> items, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<RestoreItem>> GetRestoreItemsAsync(Guid commandId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<RestoreItem>>([]);

    public Task SaveStatusNoteAsync(StatusNote note, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RemoveStatusNoteAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<StatusNote>> GetStatusNotesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<StatusNote>>([]);
}
