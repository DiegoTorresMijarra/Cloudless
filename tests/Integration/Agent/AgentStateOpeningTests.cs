using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

public sealed class AgentStateOpeningTests : IDisposable
{
    private readonly StateFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task An_empty_folder_gets_a_database_in_wal_mode_with_the_latest_schema()
    {
        await using var store = await _folder.OpenAsync();

        Assert.Equal(StateOpening.Created, store.Opening);
        Assert.True(File.Exists(_folder.DatabasePath));
        Assert.Equal("wal", _folder.Scalar("PRAGMA journal_mode"));
        Assert.Equal((long)SqliteAgentStateStore.SchemaVersion, _folder.Scalar("SELECT MAX(Version) FROM SchemaVersion"));
    }

    [Fact]
    public async Task The_schema_has_the_tables_of_the_specification()
    {
        await (await _folder.OpenAsync()).DisposeAsync();

        var tables = (string?)_folder.Scalar(
            "SELECT group_concat(name, ',') FROM (SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name)");

        Assert.Equal(
            "AgentConfig,IndexEntry,JobCopy,LocalCommand,LocalPendingPlan,LocalRun,LocalRunBatch,LocalRunEntry,LocalRunIssue,RestoreItem,SchemaVersion,SourceState,StatusNote",
            tables);
    }

    [Fact]
    public async Task Reopening_keeps_the_data()
    {
        await using (var store = await _folder.OpenAsync())
            await store.SaveSourceStateAsync(StateFolder.Source());

        await using var reopened = await _folder.OpenAsync();

        Assert.Equal(StateOpening.Existing, reopened.Opening);
        Assert.Equal(StateFolder.Source(), await reopened.GetSourceStateAsync(StateFolder.Job, "Docs"));
    }

    [Fact]
    public async Task A_corrupt_database_is_set_aside_and_no_source_keeps_its_baseline()
    {
        await FillAsync();
        Damage();

        await using var store = await _folder.OpenAsync();

        Assert.Equal(StateOpening.Rebuilt, store.Opening);
        var copy = Assert.Single(_folder.CorruptCopies());
        Assert.Matches(@"state\.db\.corrupt-\d{8}T\d{9}Z$", copy);
        Assert.All(await store.GetSourceStatesAsync(), source => Assert.Equal(BaselineState.None, source.Baseline));
        Assert.Empty(await store.GetIndexEntriesAsync(StateFolder.Job, "Docs"));
        await store.SaveSourceStateAsync(StateFolder.Source(baseline: BaselineState.None));
        Assert.Equal(1, (await store.GetSourceStateAsync(StateFolder.Job, "Docs"))!.IndexGeneration);
    }

    [Fact]
    public async Task A_file_that_is_not_a_database_is_rebuilt()
    {
        await File.WriteAllTextAsync(_folder.DatabasePath, new string('x', 8192));

        await using var store = await _folder.OpenAsync();

        Assert.Equal(StateOpening.Rebuilt, store.Opening);
        Assert.Single(_folder.CorruptCopies());
    }

    [Fact]
    public async Task A_migration_that_fails_rebuilds_the_database()
    {
        // A table of the schema already exists with no schema version: the first migration cannot run.
        _folder.Scalar("CREATE TABLE AgentConfig(Other INTEGER)");

        await using var store = await _folder.OpenAsync();

        Assert.Equal(StateOpening.Rebuilt, store.Opening);
        Assert.Single(_folder.CorruptCopies());
        await store.SetConfigAsync(new Dictionary<string, string?> { [AgentConfigKeys.DeviceName] = "portatil" });
        Assert.Equal("portatil", await store.GetConfigAsync(AgentConfigKeys.DeviceName));
    }

    [Fact]
    public async Task Only_the_last_two_corrupt_databases_are_kept_and_the_generation_keeps_growing()
    {
        var made = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            await FillAsync();
            Damage();
            await using var store = await _folder.OpenAsync();
            made.Add(_folder.CorruptCopies()[^1]);
            await Task.Delay(5);
        }

        Assert.Equal(made.Skip(1), _folder.CorruptCopies());
        await using var last = await _folder.OpenAsync();
        await last.SaveSourceStateAsync(StateFolder.Source());
        Assert.True((await last.GetSourceStateAsync(StateFolder.Job, "Docs"))!.IndexGeneration >= 1);
    }

    [Fact]
    public async Task A_rebuild_cut_short_by_a_crash_still_raises_the_generation()
    {
        await FillAsync();
        Damage();
        var dying = new SqliteStateOptions { BeforeCommit = () => throw new InvalidOperationException("the process dies") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => _folder.OpenAsync(dying));

        await using var store = await _folder.OpenAsync();
        await store.SaveSourceStateAsync(StateFolder.Source(baseline: BaselineState.None));

        Assert.Equal(StateOpening.Rebuilt, store.Opening);
        Assert.Equal(1, (await store.GetSourceStateAsync(StateFolder.Job, "Docs"))!.IndexGeneration);
    }

    [Fact]
    public async Task A_lost_index_propagates_no_deletions()
    {
        var scan = Guid.NewGuid();
        await using (var store = await _folder.OpenAsync())
        {
            await store.SaveSourceStateAsync(StateFolder.Source());
            await store.SaveIndexEntriesAsync([.. Enumerable.Range(0, 100).Select(i => StateFolder.Index($"f{i}", scan))]);
            Assert.Equal(100, (await store.GetDeletionCandidatesAsync(StateFolder.Job, "Docs", Guid.NewGuid())).Count);
        }

        File.Delete(_folder.DatabasePath);
        await using var rebuilt = await _folder.OpenAsync();

        Assert.Equal(StateOpening.Created, rebuilt.Opening);
        Assert.Empty(await rebuilt.GetDeletionCandidatesAsync(StateFolder.Job, "Docs", Guid.NewGuid()));
        await rebuilt.SaveSourceStateAsync(StateFolder.Source(baseline: BaselineState.None));
        Assert.Empty(await rebuilt.GetDeletionCandidatesAsync(StateFolder.Job, "Docs", Guid.NewGuid()));
    }

    [Fact]
    public async Task A_newer_schema_is_refused_and_the_database_is_not_modified()
    {
        await (await _folder.OpenAsync()).DisposeAsync();
        _folder.Scalar($"INSERT INTO SchemaVersion(Version, AppliedAt) VALUES ({SqliteAgentStateStore.SchemaVersion + 1}, 'x')");
        var before = await File.ReadAllBytesAsync(_folder.DatabasePath);

        var error = await Assert.ThrowsAsync<AgentStateTooNewException>(() => _folder.OpenAsync());
        await Assert.ThrowsAsync<AgentStateTooNewException>(() => _folder.OpenClientAsync());

        Assert.Contains("El agente es más antiguo que su estado", error.Message, StringComparison.Ordinal);
        Assert.Equal(SqliteAgentStateStore.SchemaVersion + 1, error.StateVersion);
        Assert.Equal(before, await File.ReadAllBytesAsync(_folder.DatabasePath));
        Assert.Empty(_folder.CorruptCopies());
    }

    [UnprivilegedFact]
    public async Task A_state_folder_without_write_permission_fails_without_creating_files_elsewhere()
    {
        if (OperatingSystem.IsWindows())
            return; // the attribute already skips; this guard is for the platform analyzer

        var locked = Directory.CreateDirectory(Path.Combine(_folder.Root, "locked")).FullName;
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var error = await Assert.ThrowsAsync<AgentStateUnavailableException>(
                () => SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(locked)));

            Assert.Contains(locked, error.Message, StringComparison.Ordinal);
            Assert.Equal([locked], Directory.GetFileSystemEntries(_folder.Root));
            Assert.Empty(Directory.GetFileSystemEntries(locked));
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task A_state_folder_that_cannot_be_created_fails_with_a_clear_error()
    {
        var file = Path.Combine(_folder.Root, "file");
        await File.WriteAllTextAsync(file, "x");
        var inside = Path.Combine(file, "state");

        var error = await Assert.ThrowsAsync<AgentStateUnavailableException>(
            () => SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(inside)));

        Assert.Contains(inside, error.Message, StringComparison.Ordinal);
        Assert.Equal([file], Directory.GetFileSystemEntries(_folder.Root));
    }

    [Fact]
    public async Task A_client_never_creates_nor_rebuilds_the_state()
    {
        await Assert.ThrowsAsync<AgentStateUnavailableException>(() => _folder.OpenClientAsync());
        Assert.Empty(Directory.GetFileSystemEntries(_folder.Root));

        await File.WriteAllTextAsync(_folder.DatabasePath, new string('x', 8192));
        await Assert.ThrowsAsync<AgentStateUnavailableException>(() => _folder.OpenClientAsync());
        Assert.Equal([_folder.DatabasePath], Directory.GetFileSystemEntries(_folder.Root));
    }

    private async Task FillAsync()
    {
        await using var store = await _folder.OpenAsync();
        var scan = Guid.NewGuid();
        await store.SaveSourceStateAsync(StateFolder.Source());
        await store.SaveIndexEntriesAsync([.. Enumerable.Range(0, 500).Select(i => StateFolder.Index($"folder/file-{i:D5}", scan))]);
    }

    /// <summary>Overwrites two pages in the middle of the database.</summary>
    private void Damage()
    {
        SqliteConnection.ClearAllPools();
        using var file = new FileStream(_folder.DatabasePath, FileMode.Open, FileAccess.ReadWrite);
        Assert.True(file.Length > 8 * 4096, "The database is too small to be damaged in the middle.");
        file.Position = file.Length / 2 / 4096 * 4096;
        var garbage = new byte[2 * 4096];
        Array.Fill(garbage, (byte)0x5A);
        file.Write(garbage);
    }
}

/// <summary>Skipped as root and on Windows, where the permission bits do not deny writing.</summary>
internal sealed class UnprivilegedFactAttribute : FactAttribute
{
    public UnprivilegedFactAttribute()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            Skip = "Needs a non-privileged user on a POSIX system.";
    }
}
