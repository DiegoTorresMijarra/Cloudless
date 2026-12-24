using System.Globalization;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;
using Microsoft.Data.Sqlite;

namespace DeviceCloud.Agent.Pc.State.Sqlite;

public sealed class SqliteStateOptions
{
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Called inside every write transaction just before its commit (tests of a process that dies).</summary>
    public Action? BeforeCommit { get; init; }
}

/// <summary>
/// Local state on SQLite: WAL, synchronous=FULL, foreign_keys=ON and secure_delete=ON (agente-pc.md 3.2).
/// Only the owner of the state (the process with the instance lock) creates, migrates or rebuilds it; the CLI
/// opens it as a client.
/// </summary>
public sealed class SqliteAgentStateStore : IAgentStateStore
{
    public const string DatabaseFileName = "state.db";

    private const int MaxIssuesPerRun = 1000;

    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly SqliteConnection _connection;

    private readonly Action? _beforeCommit;

    private SqliteTransaction? _transaction;

    private SqliteAgentStateStore(SqliteConnection connection, StateOpening opening, Action? beforeCommit)
    {
        _connection = connection;
        Opening = opening;
        _beforeCommit = beforeCommit;
    }

    public static int SchemaVersion => Schema.Migrations.Count;

    public StateOpening Opening { get; }

    public static Task<SqliteAgentStateStore> OpenOwnerAsync(
        LocalPath stateDirectory, SqliteStateOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stateDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new SqliteStateOptions();
        return Task.FromResult(Guarded(stateDirectory, () => OpenOwner(stateDirectory.Value, options)));
    }

    /// <summary>Opens an existing, up to date state without ever creating, migrating or setting it aside.</summary>
    public static Task<SqliteAgentStateStore> OpenClientAsync(
        LocalPath stateDirectory, SqliteStateOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stateDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new SqliteStateOptions();
        return Task.FromResult(Guarded(stateDirectory, () => OpenClient(stateDirectory.Value, options)));
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    public async Task WriteRestoreOutputAsync(Guid commandId, IEnumerable<string> lines, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var path = RestoreFiles.Output(StateDirectory(), commandId);
        var temporary = path + ".tmp";
        var creation = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            creation.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var writer = new StreamWriter(new FileStream(temporary, creation), new UTF8Encoding(false));
        await using (writer.ConfigureAwait(false))
        {
            foreach (var line in lines)
                await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        File.Move(temporary, path, overwrite: true);
    }

    public Task DeleteRestoreOutputsAsync(DateTimeOffset before, CancellationToken cancellationToken = default)
    {
        foreach (var file in Directory.EnumerateFiles(StateDirectory().Value, RestoreFiles.Pattern))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.GetLastWriteTimeUtc(file) < before.UtcDateTime)
                File.Delete(file);
        }

        return Task.CompletedTask;
    }

    // The database is in the state folder.
    private LocalPath StateDirectory() => new(Path.GetDirectoryName(_connection.DataSource)!);

    public Task<string?> GetConfigAsync(string key, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query("SELECT Value FROM AgentConfig WHERE Key = @key", r => r.GetString(0), ("@key", key)).FirstOrDefault(),
            cancellationToken);

    public Task SetConfigAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                foreach (var (key, value) in values)
                    SetConfig(key, value);
            },
            cancellationToken);

    public Task ReplaceJobCopiesAsync(IReadOnlyList<JobCopy> jobs, string? eTag, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                Execute("DELETE FROM JobCopy");
                foreach (var job in jobs)
                {
                    Execute(
                        "INSERT INTO JobCopy VALUES (@id, @revision, @enabled, @json, @at)",
                        ("@id", job.JobId), ("@revision", job.Revision), ("@enabled", job.Enabled), ("@json", job.Json), ("@at", job.ReceivedAt));
                }

                SetConfig(AgentConfigKeys.JobsETag, eTag);
            },
            cancellationToken);

    public Task<IReadOnlyList<JobCopy>> GetJobCopiesAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM JobCopy ORDER BY JobId",
                r => new JobCopy(Id(r, 0), r.GetInt32(1), r.GetBoolean(2), r.GetString(3), Time(r, 4))),
            cancellationToken);

    public Task SaveSourceStateAsync(SourceState source, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () => Execute(
                """
                INSERT OR REPLACE INTO SourceState VALUES (@job, @position, @name, @path, @root, @volume, @file, @baseline,
                    @scanAt, @complete, @verifyAt, @verify, @probe,
                    MAX(@generation, COALESCE((SELECT CAST(Value AS INTEGER) FROM AgentConfig WHERE Key = @key), 0)))
                """,
                ("@job", source.JobId), ("@position", source.SourcePosition), ("@name", source.SourceName),
                ("@path", source.ClientPath), ("@root", source.DeviceRootNodeId),
                ("@volume", source.RootIdentity?.VolumeId), ("@file", source.RootIdentity?.FileId.Value),
                ("@baseline", source.Baseline), ("@scanAt", source.LastScanAt), ("@complete", source.LastScanComplete),
                ("@verifyAt", source.LastFullVerifyAt), ("@verify", source.FullVerifyRequired), ("@probe", source.LastProbe),
                ("@generation", source.IndexGeneration), ("@key", AgentConfigKeys.IndexGeneration)),
            cancellationToken);

    public Task<SourceState?> GetSourceStateAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM SourceState WHERE JobId = @job AND SourceName = @name",
                ReadSource, ("@job", jobId), ("@name", sourceName)).FirstOrDefault(),
            cancellationToken);

    public Task<IReadOnlyList<SourceState>> GetSourceStatesAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(() => Query("SELECT * FROM SourceState ORDER BY JobId, SourcePosition", ReadSource), cancellationToken);

    public Task RemoveSourceAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                Execute("DELETE FROM IndexEntry WHERE JobId = @job AND SourceName = @name", ("@job", jobId), ("@name", sourceName));
                Execute("DELETE FROM SourceState WHERE JobId = @job AND SourceName = @name", ("@job", jobId), ("@name", sourceName));
            },
            cancellationToken);

    public Task ForgetDeviceAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                foreach (var table in (string[])["IndexEntry", "SourceState", "LocalRun", "LocalPendingPlan", "JobCopy", "StatusNote"])
                    Execute($"DELETE FROM {table}");
                Execute("DELETE FROM AgentConfig WHERE Key = @key", ("@key", AgentConfigKeys.JobsETag));
                // What was asked of the previous Device is not done as the new one.
                Execute(
                    """
                    UPDATE LocalCommand SET State = @cancelled
                    WHERE Kind IN (@runNow, @restore) AND State IN (@queued, @running)
                    """,
                    ("@cancelled", LocalCommandState.Cancelled), ("@runNow", LocalCommandKind.RunNow),
                    ("@restore", LocalCommandKind.Restore), ("@queued", LocalCommandState.Queued),
                    ("@running", LocalCommandState.Running));
            },
            cancellationToken);

    public Task RenameSourceAsync(Guid jobId, string sourceName, string newSourceName, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                (string, object?)[] parameters = [("@job", jobId), ("@name", sourceName), ("@new", newSourceName)];
                Execute("UPDATE SourceState SET SourceName = @new, FullVerifyRequired = 1 WHERE JobId = @job AND SourceName = @name", parameters);
                Execute("UPDATE IndexEntry SET SourceName = @new WHERE JobId = @job AND SourceName = @name", parameters);
            },
            cancellationToken);

    public Task<IndexEntry?> GetIndexEntryAsync(
        Guid jobId, string sourceName, string relativePath, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM IndexEntry WHERE JobId = @job AND SourceName = @name AND RelativePath = @path",
                ReadIndex, ("@job", jobId), ("@name", sourceName), ("@path", relativePath)).FirstOrDefault(),
            cancellationToken);

    public Task<IReadOnlyList<IndexEntry>> GetIndexEntriesAsync(Guid jobId, string sourceName, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM IndexEntry WHERE JobId = @job AND SourceName = @name ORDER BY RelativePath",
                ReadIndex, ("@job", jobId), ("@name", sourceName)),
            cancellationToken);

    public Task SaveIndexEntriesAsync(IReadOnlyList<IndexEntry> entries, CancellationToken cancellationToken = default) =>
        WriteAsync(() => SaveIndex(entries), cancellationToken);

    public Task RemoveIndexEntriesAsync(
        Guid jobId, string sourceName, IReadOnlyList<string> relativePaths, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                foreach (var path in relativePaths)
                {
                    Execute(
                        "DELETE FROM IndexEntry WHERE JobId = @job AND SourceName = @name AND RelativePath = @path",
                        ("@job", jobId), ("@name", sourceName), ("@path", path));
                }
            },
            cancellationToken);

    public Task MarkSeenAsync(
        Guid jobId, string sourceName, IReadOnlyList<string> relativePaths, Guid scanId, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                foreach (var path in relativePaths)
                {
                    Execute(
                        "UPDATE IndexEntry SET LastSeenScanId = @scan WHERE JobId = @job AND SourceName = @name AND RelativePath = @path",
                        ("@scan", scanId), ("@job", jobId), ("@name", sourceName), ("@path", path));
                }
            },
            cancellationToken);

    public Task<IReadOnlyList<IndexEntry>> GetDeletionCandidatesAsync(
        Guid jobId, string sourceName, Guid scanId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                """
                SELECT e.* FROM IndexEntry e
                JOIN SourceState s ON s.JobId = e.JobId AND s.SourceName = e.SourceName
                WHERE e.JobId = @job AND e.SourceName = @name AND s.Baseline = @baseline
                    AND e.State = @state AND e.LastSeenScanId <> @scan
                ORDER BY e.RelativePath
                """,
                ReadIndex,
                ("@job", jobId), ("@name", sourceName), ("@baseline", BaselineState.Established),
                ("@state", IndexEntryState.Confirmed), ("@scan", scanId)),
            cancellationToken);

    // Upserts, never REPLACE: replacing a run would cascade to its batches, entries and issues.
    public Task SaveRunAsync(LocalRun run, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () => Execute(
                """
                INSERT INTO LocalRun VALUES (@id, @job, @revision, @server, @trigger, @kind, @phase, @scan, @started,
                    @finished, @reason, @stats)
                ON CONFLICT (Id) DO UPDATE SET JobRevision = @revision, ServerRunId = @server, Trigger = @trigger,
                    Kind = @kind, Phase = @phase, ScanId = @scan, FinishedAt = @finished, EndReason = @reason, Stats = @stats
                """,
                ("@id", run.Id), ("@job", run.JobId), ("@revision", run.JobRevision), ("@server", run.ServerRunId),
                ("@trigger", run.Trigger), ("@kind", run.Kind), ("@phase", run.Phase), ("@scan", run.ScanId),
                ("@started", run.StartedAt), ("@finished", run.FinishedAt), ("@reason", run.EndReason), ("@stats", run.StatsJson)),
            cancellationToken);

    public Task<LocalRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query("SELECT * FROM LocalRun WHERE Id = @id", ReadRun, ("@id", runId)).FirstOrDefault(),
            cancellationToken);

    public Task<IReadOnlyList<LocalRun>> GetUnfinishedRunsAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM LocalRun WHERE Phase NOT IN (@done, @failed, @cancelled) ORDER BY StartedAt",
                ReadRun,
                ("@done", LocalRunPhase.Done), ("@failed", LocalRunPhase.Failed), ("@cancelled", LocalRunPhase.Cancelled)),
            cancellationToken);

    public Task<LocalRun?> GetLatestRunAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM LocalRun WHERE JobId = @job ORDER BY StartedAt DESC, rowid DESC LIMIT 1",
                ReadRun, ("@job", jobId)).FirstOrDefault(),
            cancellationToken);

    public Task ReplacePendingPlanAsync(Guid jobId, IReadOnlyList<PendingPlanEntry> entries, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                Execute("DELETE FROM LocalPendingPlan WHERE JobId = @job", ("@job", jobId));
                foreach (var entry in entries)
                {
                    Execute(
                        "INSERT INTO LocalPendingPlan VALUES (@job, @seq, @source, @path, @kind, @size, @mtime, @hash)",
                        ("@job", jobId), ("@seq", entry.Seq), ("@source", entry.SourceName), ("@path", entry.RelativePath),
                        ("@kind", entry.Kind), ("@size", entry.Size), ("@mtime", entry.MTimeUtc), ("@hash", entry.Sha256));
                }
            },
            cancellationToken);

    public Task<IReadOnlyList<PendingPlanEntry>> GetPendingPlanAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM LocalPendingPlan WHERE JobId = @job ORDER BY Seq",
                r => new PendingPlanEntry(
                    Id(r, 0), r.GetInt32(1), r.GetString(2), r.GetString(3), Value<PlanEntryKind>(r, 4),
                    LongOrNull(r, 5), TimeOrNull(r, 6), TextOrNull(r, 7)),
                ("@job", jobId)),
            cancellationToken);

    public Task SaveRunBatchAsync(LocalRunBatch batch, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () => Execute(
                "INSERT OR REPLACE INTO LocalRunBatch VALUES (@run, @seq, @batch, @entries, @deletions, @state)",
                ("@run", batch.LocalRunId), ("@seq", batch.Seq), ("@batch", batch.BatchId),
                ("@entries", batch.EntryCount), ("@deletions", batch.DeletionCount), ("@state", batch.State)),
            cancellationToken);

    public Task<IReadOnlyList<LocalRunBatch>> GetRunBatchesAsync(Guid runId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM LocalRunBatch WHERE LocalRunId = @run ORDER BY Seq",
                r => new LocalRunBatch(Id(r, 0), r.GetInt32(1), Id(r, 2), r.GetInt32(3), r.GetInt32(4), Value<LocalRunBatchState>(r, 5)),
                ("@run", runId)),
            cancellationToken);

    public Task SaveRunEntriesAsync(IReadOnlyList<LocalRunEntry> entries, CancellationToken cancellationToken = default) =>
        WriteAsync(() => SaveEntries(entries), cancellationToken);

    public Task<IReadOnlyList<LocalRunEntry>> GetRunEntriesAsync(Guid runId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM LocalRunEntry WHERE LocalRunId = @run ORDER BY Seq",
                r => new LocalRunEntry(
                    Id(r, 0), r.GetInt32(1), r.GetString(2), r.GetString(3), Value<PlanEntryKind>(r, 4),
                    LongOrNull(r, 5), TimeOrNull(r, 6), TextOrNull(r, 7), IdOrNull(r, 8), TextOrNull(r, 9),
                    TextOrNull(r, 10), TextOrNull(r, 11), r.GetInt32(12)),
                ("@run", runId)),
            cancellationToken);

    public Task SaveEntryResultsAsync(
        IReadOnlyList<LocalRunEntry> entries,
        IReadOnlyList<IndexEntry> indexEntries,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                SaveEntries(entries);
                SaveIndex(indexEntries);
            },
            cancellationToken);

    public Task AddRunIssuesAsync(IReadOnlyList<LocalRunIssue> issues, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                foreach (var issue in issues)
                {
                    Execute(
                        """
                        INSERT OR REPLACE INTO LocalRunIssue SELECT @run, @seq, @source, @path, @code
                        WHERE (SELECT COUNT(*) FROM LocalRunIssue WHERE LocalRunId = @run) < @max
                        """,
                        ("@run", issue.LocalRunId), ("@seq", issue.Seq), ("@source", issue.SourceName),
                        ("@path", issue.RelativePath), ("@code", issue.Code), ("@max", MaxIssuesPerRun));
                }
            },
            cancellationToken);

    public Task<IReadOnlyList<LocalRunIssue>> GetRunIssuesAsync(Guid runId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM LocalRunIssue WHERE LocalRunId = @run ORDER BY Seq",
                r => new LocalRunIssue(Id(r, 0), r.GetInt32(1), r.GetString(2), TextOrNull(r, 3), r.GetString(4)),
                ("@run", runId)),
            cancellationToken);

    public Task AddCommandAsync(LocalCommand command, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () => Execute(
                "INSERT INTO LocalCommand VALUES (@id, @kind, @args, @state, @progress, @result, @created, @updated, @pid)",
                CommandParameters(command)),
            cancellationToken);

    public Task<bool> UpdateCommandAsync(LocalCommand command, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () =>
            {
                var argumentsReplaced = false;
                var updated = false;
                InTransaction(() =>
                {
                    var current = Query(
                        "SELECT * FROM LocalCommand WHERE Id = @id", ReadCommand, ("@id", command.Id)).FirstOrDefault();
                    if (current is null or { State: LocalCommandState.Succeeded or LocalCommandState.Failed or LocalCommandState.Cancelled })
                        return;

                    Execute(
                        """
                        UPDATE LocalCommand SET Kind = @kind, Args = @args, State = @state, Progress = @progress,
                            Result = @result, CreatedAt = @created, UpdatedAt = @updated, RequestedByPid = @pid
                        WHERE Id = @id
                        """,
                        CommandParameters(command));
                    argumentsReplaced = current.ArgsJson != command.ArgsJson;
                    updated = true;
                });

                // The WAL still holds the old pages: empty it so a redeemed link code cannot be read (agente-pc.md 3.2).
                if (argumentsReplaced)
                    Execute("PRAGMA wal_checkpoint(TRUNCATE)");
                return updated;
            },
            cancellationToken);

    public Task<LocalCommand?> GetCommandAsync(Guid commandId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query("SELECT * FROM LocalCommand WHERE Id = @id", ReadCommand, ("@id", commandId)).FirstOrDefault(),
            cancellationToken);

    public Task<IReadOnlyList<LocalCommand>> GetCommandsAsync(LocalCommandState state, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query("SELECT * FROM LocalCommand WHERE State = @state ORDER BY CreatedAt, rowid", ReadCommand, ("@state", state)),
            cancellationToken);

    public Task SaveRestoreItemsAsync(IReadOnlyList<RestoreItem> items, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () =>
            {
                foreach (var item in items)
                {
                    Execute(
                        "INSERT OR REPLACE INTO RestoreItem VALUES (@command, @seq, @server, @node, @version, @hash, @size, @mtime, @local, @state, @reason)",
                        ("@command", item.CommandId), ("@seq", item.Seq), ("@server", item.ServerPath), ("@node", item.NodeId),
                        ("@version", item.VersionId), ("@hash", item.Sha256), ("@size", item.Size), ("@mtime", item.SourceMTime),
                        ("@local", item.LocalPath), ("@state", item.State), ("@reason", item.Reason));
                }
            },
            cancellationToken);

    public Task<IReadOnlyList<RestoreItem>> GetRestoreItemsAsync(Guid commandId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM RestoreItem WHERE CommandId = @command ORDER BY Seq",
                r => new RestoreItem(
                    Id(r, 0), r.GetInt32(1), r.GetString(2), Id(r, 3), Id(r, 4), r.GetString(5), r.GetInt64(6),
                    Time(r, 7), r.GetString(8), Value<RestoreItemState>(r, 9), TextOrNull(r, 10)),
                ("@command", commandId)),
            cancellationToken);

    public Task PruneAsync(IReadOnlyCollection<Guid> listedJobIds, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listedJobIds);
        return ReadAsync(
            () =>
            {
                InTransaction(() =>
                {
                    PruneRuns();
                    PruneJobs(listedJobIds.ToHashSet(), now);
                    PruneRestores(now - StateRetention.Age);
                });
                ReleaseFreePages();
                return true;
            },
            cancellationToken);
    }

    public Task SaveStatusNoteAsync(StatusNote note, CancellationToken cancellationToken = default) =>
        WriteAsync(
            () => Execute(
                "INSERT OR REPLACE INTO StatusNote VALUES (@key, @severity, @json, @at)",
                ("@key", note.Key), ("@severity", note.Severity), ("@json", note.Json), ("@at", note.At)),
            cancellationToken);

    public Task RemoveStatusNoteAsync(string key, CancellationToken cancellationToken = default) =>
        WriteAsync(() => Execute("DELETE FROM StatusNote WHERE Key = @key", ("@key", key)), cancellationToken);

    public Task<IReadOnlyList<StatusNote>> GetStatusNotesAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(
            () => Query(
                "SELECT * FROM StatusNote ORDER BY Key",
                r => new StatusNote(r.GetString(0), Value<StatusSeverity>(r, 1), r.GetString(2), Time(r, 3))),
            cancellationToken);

    private static SqliteAgentStateStore Guarded(LocalPath directory, Func<SqliteAgentStateStore> open)
    {
        try
        {
            return open();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException)
        {
            throw new AgentStateUnavailableException(
                $"No se puede abrir el estado del agente en la carpeta «{directory}»: {error.Message}", error);
        }
    }

    private static SqliteAgentStateStore OpenOwner(string directory, SqliteStateOptions options)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(directory);
        else
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // A read-only folder or database would otherwise be opened and fail only at the first write.
        using (new FileStream(Path.Combine(directory, $".probe-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
        {
        }

        var path = Path.Combine(directory, DatabaseFileName);
        var now = options.Time.GetUtcNow();
        int? generation = null;
        var opening = StateOpening.Created;
        if (!File.Exists(path))
        {
            StateDatabase.DeleteCompanions(path);
        }
        else
        {
            switch (StateDatabase.Inspect(path, quickCheck: true))
            {
                case null:
                    generation = StateDatabase.SetAside(path, now);
                    break;
                case { } version when version > SchemaVersion:
                    throw new AgentStateTooNewException(version, SchemaVersion);
                case > 0:
                    opening = StateOpening.Existing;
                    break;
            }
        }

        // A process that died between setting a database aside and creating the new one left only the copy.
        if (generation is null && opening == StateOpening.Created)
            generation = StateDatabase.PendingGeneration(path);

        try
        {
            return Create(path, now, generation, generation is null ? opening : StateOpening.Rebuilt, options);
        }
        catch (SqliteException error) when (generation is null && File.Exists(path) && StateDatabase.IsDamage(error))
        {
            // A migration that fails: the same treatment as a damaged database.
            return Create(path, now, StateDatabase.SetAside(path, now), StateOpening.Rebuilt, options);
        }
    }

    private static SqliteAgentStateStore Create(
        string path, DateTimeOffset now, int? generation, StateOpening opening, SqliteStateOptions options)
    {
        var connection = StateDatabase.Open(path, SqliteOpenMode.ReadWriteCreate);
        try
        {
            // Only takes effect on a database with nothing in it yet; one from before reuses its free pages instead.
            StateDatabase.Execute(connection, "PRAGMA auto_vacuum = INCREMENTAL");
            StateDatabase.Execute(connection, "PRAGMA journal_mode = WAL");
            Configure(connection);
            StateDatabase.Migrate(connection, now, generation, options.BeforeCommit);
            return new SqliteAgentStateStore(connection, opening, options.BeforeCommit);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static SqliteAgentStateStore OpenClient(string directory, SqliteStateOptions options)
    {
        var path = Path.Combine(directory, DatabaseFileName);
        var version = File.Exists(path) ? StateDatabase.Inspect(path, quickCheck: false) : 0;
        if (version > SchemaVersion)
            throw new AgentStateTooNewException(version.Value, SchemaVersion);
        if (version != SchemaVersion)
        {
            throw new AgentStateUnavailableException(
                $"El estado del agente en la carpeta «{directory}» no está preparado: arranca el agente en segundo plano.");
        }

        var connection = StateDatabase.Open(path, SqliteOpenMode.ReadWrite);
        Configure(connection);
        return new SqliteAgentStateStore(connection, StateOpening.Existing, options.BeforeCommit);
    }

    // busy_timeout also makes a checkpoint wait for the readers of the other process.
    private static void Configure(SqliteConnection connection) => StateDatabase.Execute(
        connection, "PRAGMA synchronous = FULL; PRAGMA foreign_keys = ON; PRAGMA secure_delete = ON; PRAGMA busy_timeout = 5000");

    // SQLite is synchronous; one connection per store, one operation at a time.
    private async Task<T> ReadAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return work();
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task WriteAsync(Action work, CancellationToken cancellationToken) =>
        ReadAsync(
            () =>
            {
                InTransaction(work);
                return true;
            },
            cancellationToken);

    private void InTransaction(Action work)
    {
        using var transaction = _connection.BeginTransaction();
        _transaction = transaction;
        try
        {
            work();
            _beforeCommit?.Invoke();
            transaction.Commit();
        }
        finally
        {
            _transaction = null;
        }
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, Stored(value));
        return command;
    }

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        command.ExecuteNonQuery();
    }

    private IReadOnlyList<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(map(reader));
        return rows;
    }

    private void SetConfig(string key, string? value)
    {
        if (value is null)
            Execute("DELETE FROM AgentConfig WHERE Key = @key", ("@key", key));
        else
            Execute("INSERT OR REPLACE INTO AgentConfig VALUES (@key, @value)", ("@key", key), ("@value", value));
    }

    private void SaveEntries(IReadOnlyList<LocalRunEntry> entries)
    {
        foreach (var entry in entries)
        {
            Execute(
                "INSERT OR REPLACE INTO LocalRunEntry VALUES (@run, @seq, @source, @path, @kind, @size, @mtime, @hash, @entry, @result, @upload, @tus, @attempts)",
                ("@run", entry.LocalRunId), ("@seq", entry.Seq), ("@source", entry.SourceName), ("@path", entry.RelativePath),
                ("@kind", entry.Kind), ("@size", entry.Size), ("@mtime", entry.MTimeUtc), ("@hash", entry.Sha256),
                ("@entry", entry.EntryId), ("@result", entry.Result), ("@upload", entry.UploadId),
                ("@tus", entry.TusLocation), ("@attempts", entry.Attempts));
        }
    }

    private void SaveIndex(IReadOnlyList<IndexEntry> entries)
    {
        foreach (var entry in entries)
        {
            Execute(
                "INSERT OR REPLACE INTO IndexEntry VALUES (@job, @source, @path, @size, @mtime, @hash, @file, @state, @result, @scan, @confirmed)",
                ("@job", entry.JobId), ("@source", entry.SourceName), ("@path", entry.RelativePath), ("@size", entry.Size),
                ("@mtime", entry.MTimeUtc), ("@hash", entry.Sha256), ("@file", entry.FileIdentity?.Value),
                ("@state", entry.State), ("@result", entry.LastResult), ("@scan", entry.LastSeenScanId),
                ("@confirmed", entry.ConfirmedAt));
        }
    }

    private void PruneRuns()
    {
        (string, object?)[] finished =
            [("@done", LocalRunPhase.Done), ("@failed", LocalRunPhase.Failed), ("@cancelled", LocalRunPhase.Cancelled)];
        const string Finished = "SELECT Id FROM LocalRun WHERE Phase IN (@done, @failed, @cancelled)";
        Execute($"DELETE FROM LocalRunEntry WHERE LocalRunId IN ({Finished})", finished);
        Execute($"DELETE FROM LocalRunBatch WHERE LocalRunId IN ({Finished})", finished);
        Execute(
            """
            DELETE FROM LocalRun WHERE Phase IN (@done, @failed, @cancelled) AND Id IN (SELECT Id FROM (
                SELECT Id, ROW_NUMBER() OVER (PARTITION BY JobId ORDER BY StartedAt DESC, rowid DESC) AS Age FROM LocalRun)
                WHERE Age > @keep)
            """,
            [.. finished, ("@keep", StateRetention.RunsPerJob)]);
    }

    private void PruneJobs(HashSet<Guid> listed, DateTimeOffset now)
    {
        const string Mark = "jobAbsentSince:";
        var marks = Query(
                "SELECT Key, Value FROM AgentConfig WHERE Key LIKE 'jobAbsentSince:%'",
                r => (Job: Guid.Parse(r.GetString(0)[Mark.Length..]), Since: Time(r, 1)))
            .ToDictionary(m => m.Job, m => m.Since);
        foreach (var job in marks.Keys.Where(listed.Contains))
            SetConfig(Mark + job.ToString("D"), null);

        // IndexEntry is large and its key starts with the Job: it is walked from one Job to the next instead of read whole.
        var withState = Query(
            """
            WITH RECURSIVE Indexed(Id) AS (
                SELECT MIN(JobId) FROM IndexEntry
                UNION ALL
                SELECT (SELECT MIN(JobId) FROM IndexEntry WHERE JobId > Indexed.Id) FROM Indexed WHERE Id IS NOT NULL)
            SELECT Id FROM Indexed WHERE Id IS NOT NULL
            UNION SELECT JobId FROM SourceState
            UNION SELECT JobId FROM LocalRun
            UNION SELECT JobId FROM LocalPendingPlan
            """,
            r => Id(r, 0));

        foreach (var job in withState.Where(j => !listed.Contains(j)))
        {
            var key = Mark + job.ToString("D");
            if (!marks.TryGetValue(job, out var since))
            {
                SetConfig(key, now.ToString("O", CultureInfo.InvariantCulture));
                continue;
            }

            var unfinished = Query(
                "SELECT 1 FROM LocalRun WHERE JobId = @job AND Phase NOT IN (@done, @failed, @cancelled) LIMIT 1",
                _ => true,
                ("@job", job), ("@done", LocalRunPhase.Done), ("@failed", LocalRunPhase.Failed), ("@cancelled", LocalRunPhase.Cancelled));
            if (now - since < StateRetention.Age || unfinished.Count > 0)
                continue;

            foreach (var table in (string[])["SourceState", "IndexEntry", "LocalRun", "LocalPendingPlan"])
                Execute($"DELETE FROM {table} WHERE JobId = @job", ("@job", job));
            SetConfig(key, null);
        }
    }

    // The items go with their command.
    private void PruneRestores(DateTimeOffset before) => Execute(
        "DELETE FROM LocalCommand WHERE Kind = @kind AND State IN (@succeeded, @failed, @cancelled) AND UpdatedAt <= @before",
        ("@kind", LocalCommandKind.Restore), ("@succeeded", LocalCommandState.Succeeded), ("@failed", LocalCommandState.Failed),
        ("@cancelled", LocalCommandState.Cancelled), ("@before", before));

    // Gives back the pages the deletions left, without rewriting the database as VACUUM does. Each row read frees one page.
    private void ReleaseFreePages()
    {
        using var command = Command("PRAGMA incremental_vacuum", []);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
        }
    }

    private static (string, object?)[] CommandParameters(LocalCommand command) =>
    [
        ("@id", command.Id), ("@kind", command.Kind), ("@args", command.ArgsJson), ("@state", command.State),
        ("@progress", command.ProgressJson), ("@result", command.ResultJson), ("@created", command.CreatedAt),
        ("@updated", command.UpdatedAt), ("@pid", command.RequestedByPid),
    ];

    // Identifiers and enums are stored as text; dates as UTC ISO 8601, which sorts chronologically.
    private static object Stored(object? value) => value switch
    {
        null => DBNull.Value,
        Guid id => id.ToString("D"),
        Enum name => name.ToString(),
        DateTimeOffset time => time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        bool flag => flag ? 1 : 0,
        _ => value,
    };

    private static Guid Id(SqliteDataReader r, int i) => Guid.Parse(r.GetString(i));

    private static Guid? IdOrNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Id(r, i);

    private static string? TextOrNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static long? LongOrNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);

    private static DateTimeOffset Time(SqliteDataReader r, int i) =>
        DateTimeOffset.Parse(r.GetString(i), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static DateTimeOffset? TimeOrNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Time(r, i);

    private static TEnum Value<TEnum>(SqliteDataReader r, int i)
        where TEnum : struct, Enum => Enum.Parse<TEnum>(r.GetString(i));

    private static SourceState ReadSource(SqliteDataReader r) => new(
        Id(r, 0), r.GetInt32(1), r.GetString(2), r.GetString(3), Id(r, 4),
        r.IsDBNull(5) ? null : new RootIdentity(r.GetString(5), new FileId(r.GetString(6))),
        Value<BaselineState>(r, 7), TimeOrNull(r, 8), r.GetBoolean(9), TimeOrNull(r, 10), r.GetBoolean(11),
        Value<SourceProbeState>(r, 12), r.GetInt32(13));

    private static IndexEntry ReadIndex(SqliteDataReader r) => new(
        Id(r, 0), r.GetString(1), r.GetString(2), r.GetInt64(3), Time(r, 4), r.GetString(5),
        r.IsDBNull(6) ? null : new FileId(r.GetString(6)), Value<IndexEntryState>(r, 7), TextOrNull(r, 8),
        Id(r, 9), TimeOrNull(r, 10));

    private static LocalRun ReadRun(SqliteDataReader r) => new(
        Id(r, 0), Id(r, 1), r.GetInt32(2), IdOrNull(r, 3), Value<RunTrigger>(r, 4), Value<LocalRunKind>(r, 5),
        Value<LocalRunPhase>(r, 6), Id(r, 7), Time(r, 8), TimeOrNull(r, 9), TextOrNull(r, 10), TextOrNull(r, 11));

    private static LocalCommand ReadCommand(SqliteDataReader r) => new(
        Id(r, 0), Value<LocalCommandKind>(r, 1), r.GetString(2), Value<LocalCommandState>(r, 3), TextOrNull(r, 4),
        TextOrNull(r, 5), Time(r, 6), Time(r, 7), r.GetInt32(8));
}
