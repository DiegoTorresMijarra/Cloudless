using System.Text;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Client.Tus;
using DeviceCloud.Contract.Tests.Agent;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Windows.Tests;

/// <summary>Issue 0213: whole runs of the engine over the Windows file system, against the fake server.</summary>
[Trait("Category", WindowsCategory.Name)]
public sealed class BackupTests : IDisposable
{
    private static readonly Guid JobId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly Sandbox _sandbox = new();
    private readonly FakeBackupServer _server = new(JobId);
    private readonly List<string> _log = [];

    public void Dispose() => _sandbox.Dispose();

    [WindowsFact]
    public async Task A_path_over_300_characters_is_uploaded_and_a_junction_to_the_system_is_only_noted()
    {
        var source = _sandbox.Folder("docs");
        var relative = string.Join('/', Enumerable.Repeat(new string('d', 60), 5)) + "/long.txt";
        var file = Path.Combine([source, .. relative.Split('/')]);
        Assert.True(file.Length > 300, $"Only {file.Length} characters: {file}");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "long");
        Sandbox.Junction(Path.Combine(source, "win"), Environment.GetFolderPath(Environment.SpecialFolder.Windows));

        var outcome = await RunAsync(source);

        Assert.True(outcome.Status == RunStatus.Completed, Seen(outcome));
        Assert.True(_server.Uploaded.SequenceEqual(["Docs/" + relative]), Seen(outcome));
        Assert.True(Issues().Contains(("Docs", "win", "client_symlink_skipped")), Seen(outcome));
    }

    [WindowsFact]
    public async Task A_locked_file_is_noted_and_uploaded_by_the_next_run_once_released()
    {
        var source = _sandbox.Folder("docs");
        File.WriteAllText(Path.Combine(source, "free.txt"), "free");
        var locked = Path.Combine(source, "locked.txt");
        File.WriteAllText(locked, "locked");

        RunOutcome first;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            first = await RunAsync(source);

        Assert.True(first.Status == RunStatus.Completed, Seen(first));
        Assert.True(_server.Uploaded.SequenceEqual(["Docs/free.txt"]), Seen(first));
        Assert.True(Issues().Contains(("Docs", "locked.txt", "client_file_locked")), Seen(first));

        var second = await RunAsync(source);

        Assert.True(second.Status == RunStatus.Completed, Seen(second));
        Assert.True(_server.Uploaded.Contains("Docs/locked.txt"), Seen(second));
    }

    [WindowsFact]
    public async Task A_source_on_a_network_drive_or_UNC_path_is_unsupported_and_deletes_nothing()
    {
        var source = _sandbox.Folder("docs");
        File.WriteAllText(Path.Combine(source, "a.txt"), "alpha");
        var unc = $@"\\localhost\{source[0]}$\{source[3..]}";
        var letter = "ZYXWVUTSRQ".First(c => !DriveInfo.GetDrives().Any(d => d.Name[0] == c));
        var drive = letter + ":";

        // There is something in the index that a wrong reading of the next runs would delete.
        var local = await RunAsync(source);
        Assert.True(_server.Uploaded.SequenceEqual(["Docs/a.txt"]), Seen(local));

        var mapped = Sandbox.Run("net.exe", "use", drive, unc, "/persistent:no");
        Assert.True(mapped.Exit == 0, $"net use {drive} {unc} exited {mapped.Exit}: {mapped.Output}");
        try
        {
            Assert.True(File.Exists($@"{drive}\a.txt"), $@"{drive}\a.txt is not there after net use: {mapped.Output}");
            foreach (var path in new[] { drive + @"\", unc })
            {
                var before = _server.Completes.Count;
                var outcome = await RunAsync(path);

                var seen = $"source {path}; {Seen(outcome)}";
                Assert.True(_server.Completes.Count > before, seen);
                Assert.True(_server.Completes[^1].ClientIssues.Any(i => i.Code == "client_source_unsupported"), seen);
                Assert.True(_server.Batches.All(b => b.Deletions is not { Count: > 0 }), seen);
                Assert.True(_server.Uploaded.Count == 1, seen);
            }
        }
        finally
        {
            Sandbox.Run("net.exe", "use", drive, "/delete", "/y");
        }
    }

    private IEnumerable<(string, string, string)> Issues() =>
        _server.Completes.SelectMany(c => c.ClientIssues).Select(i => (i.Source, i.Path, i.Code));

    private string Seen(RunOutcome outcome) => new StringBuilder()
        .AppendLine($"outcome: {outcome.Status} {outcome.Code}")
        .AppendLine($"uploaded: {string.Join(" | ", _server.Uploaded)}")
        .AppendLine($"issues: {string.Join(" | ", Issues())}")
        .AppendLine($"log: {string.Join(" | ", _log)}")
        .ToString();

    private async Task<RunOutcome> RunAsync(string source)
    {
        var job = new AgentJob(
            JobId, "Docs", 1, true, Guid.Parse("22222222-2222-2222-2222-222222222222"), DeleteMode.Propagate,
            new AgentSchedule(ScheduleKind.Interval, 60, null, "Europe/Madrid", false, false),
            [new AgentJobSource("Docs", source, null)], null, false);
        var limits = new ProtocolLimits(1000, 1 << 20, 200_000, 1024, 64, 1 << 30, 1 << 23, 4, 600, 600, 60, 7, 60, 2);
        await using var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(_sandbox.Folder("state")), null);
        var executor = new RunExecutor(
            _server, new FakeUploader(_server), state, Machine.Files(), Machine.Environment(), new Plugged(),
            new BandwidthLimiter(null, TimeProvider.System), TimeProvider.System, log: _log.Add);
        return await executor.RunAsync(job, limits, RunTrigger.Manual, Ct);
    }

    private sealed class Plugged : IDeviceConditions
    {
        public Task<ConditionState> IsOnUnmeteredNetworkAsync(CancellationToken ct) => Task.FromResult(ConditionState.Met);

        public Task<ConditionState> IsOnExternalPowerAsync(CancellationToken ct) => Task.FromResult(ConditionState.Met);
    }
}
