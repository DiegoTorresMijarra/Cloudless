using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Contracts.Backup.V1;
using Microsoft.Data.Sqlite;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>A temporary state folder with a real SQLite database.</summary>
internal sealed class StateFolder : IDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    public static readonly Guid Job = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public string Root { get; } = Directory.CreateTempSubdirectory("agent-state-").FullName;

    public string DatabasePath => Path.Combine(Root, "state.db");

    public Task<SqliteAgentStateStore> OpenAsync(SqliteStateOptions? options = null) =>
        SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(Root), options);

    public Task<SqliteAgentStateStore> OpenClientAsync() => SqliteAgentStateStore.OpenClientAsync(new LocalPath(Root));

    public string[] CorruptCopies() => Directory.GetFiles(Root, "state.db.corrupt-*")
        .Where(f => !f.EndsWith("-wal", StringComparison.Ordinal) && !f.EndsWith("-shm", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal)
        .ToArray();

    public object? Scalar(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }

    public static SourceState Source(string name = "Docs", BaselineState baseline = BaselineState.Established) => new(
        Job, 0, name, "/home/ana/docs", Guid.Parse("22222222-2222-2222-2222-222222222222"),
        new RootIdentity("vol-1", new FileId("42")), baseline, Now, true, null, false, SourceProbeState.Ok, 0);

    public static IndexEntry Index(
        string path, Guid scanId, string source = "Docs", IndexEntryState state = IndexEntryState.Confirmed) => new(
        Job, source, path, 10, Now, new string('a', 64), new FileId("7"), state, "unchanged", scanId, Now);

    public static LocalRun Run(Guid id, LocalRunPhase phase = LocalRunPhase.Uploading) => new(
        id, Job, 3, Guid.NewGuid(), RunTrigger.Manual, LocalRunKind.Normal, phase, Guid.NewGuid(), Now, null, null, null);

    public static LocalRunEntry RunEntry(Guid runId, int seq, string path, string? result = null) => new(
        runId, seq, "Docs", path, PlanEntryKind.File, 10, Now, new string('a', 64), null, result, null, null, 0);
}
