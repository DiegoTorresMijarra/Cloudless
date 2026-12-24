using System.Runtime.Versioning;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Restore;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0204 on the real Linux file system, with links, a real state database and a fake content server.</summary>
[SupportedOSPlatform("linux")]
public sealed class RestoreEngineLinuxTests : IAsyncLifetime
{
    private static readonly Guid Root = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Then = new(2020, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly StateFolder _folder = new();
    private readonly string _root = Directory.CreateTempSubdirectory("restore-").FullName;
    private readonly FakeRestoreServer _server = new();
    private SqliteAgentStateStore _state = null!;

    private string Destination => Path.Combine(_root, "destination");

    private string Outside => Path.Combine(_root, "outside");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Destination);
        Directory.CreateDirectory(Outside);
        _state = await _folder.OpenAsync();
    }

    public async Task DisposeAsync()
    {
        await _state.DisposeAsync();
        _folder.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private sealed class NoTrash : ITrashBin
    {
        public Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct) => Task.FromResult(TrashResult.NotAvailable);
    }

    private async Task<Guid> CommandAsync()
    {
        var command = Guid.NewGuid();
        await _state.AddCommandAsync(
            new LocalCommand(command, LocalCommandKind.Restore, "{}", LocalCommandState.Running, null, null,
                StateFolder.Now, StateFolder.Now, Environment.ProcessId), Ct);
        return command;
    }

    private async Task<RestoreReport> RunAsync(Guid? command = null, bool overwrite = false, int downloads = 1)
    {
        var engine = new RestoreEngine(
            _server, new LinuxFileSystem(), new NoTrash(), _state, new JobRunGate(), TimeProvider.System,
            new RestoreEngineOptions { RetryDelay = TimeSpan.Zero });
        return await engine.RunAsync(
            new RestoreRequest(command ?? await CommandAsync(), Root, "", new RestoreTarget.Folder(new LocalPath(Destination)))
            {
                Overwrite = overwrite, MaxConcurrentDownloads = downloads,
            }, Ct);
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private string At(string relative) => Path.Combine(Destination, relative);

    private string[] Names(string directory) =>
        Directory.GetFileSystemEntries(directory).Select(e => Path.GetFileName(e)).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Restores_checked_with_the_source_date_and_keeps_the_replaced_file()
    {
        File.WriteAllText(At("a.txt"), "local");
        _server.AddFile("a.txt", Bytes("server"), Then);
        _server.AddFile("docs/b.txt", Bytes("bb"), Then.AddDays(1));

        var report = await RunAsync(overwrite: true);

        Assert.All(report.Items, i => Assert.Equal((RestoreItemState.Done, (string?)null), (i.State, i.Reason)));
        Assert.Equal(("server", "bb"), (File.ReadAllText(At("a.txt")), File.ReadAllText(At("docs/b.txt"))));
        Assert.Equal(Then.AddDays(1).UtcDateTime, File.GetLastWriteTimeUtc(At("docs/b.txt")));
        var replaced = report.Items.Single(i => i.ServerPath == "a.txt").Replaced!;
        Assert.Equal(ReplacedFileLocation.Renamed, replaced.Location);
        Assert.Equal("local", File.ReadAllText(replaced.Path!.Value));
        Assert.Equal(["a.txt", replaced.Path.Name, "docs"], Names(Destination));
    }

    // Escenario: el destino Docs es un enlace
    [Fact]
    public async Task A_folder_that_is_a_link_gets_nothing()
    {
        Directory.CreateSymbolicLink(At("Docs"), Outside);
        _server.AddFile("Docs/a.txt", Bytes("a"));

        var report = await RunAsync();

        Assert.Equal(RestoreReasons.ReparsePointInPath, Assert.Single(report.Items).Reason);
        Assert.Empty(Names(Outside));
    }

    // Escenario: una carpeta se cambia por un enlace a mitad de la restauracion
    [Fact]
    public async Task A_folder_swapped_for_a_link_during_the_restore_never_leads_outside()
    {
        var first = _server.AddFile("Docs/a.txt", Bytes("a"));
        _server.AddFile("Docs/b.txt", Bytes("b"));
        _server.OnDownload = (version, _) =>
        {
            if (version == first.VersionId)
            {
                Directory.Move(At("Docs"), At("moved"));
                Directory.CreateSymbolicLink(At("Docs"), Outside);
            }

            return null;
        };

        var report = await RunAsync();

        Assert.Empty(Names(Outside));
        Assert.Equal("a", File.ReadAllText(At("moved/a.txt")));
        Assert.Equal(RestoreReasons.ReparsePointInPath, report.Items.Single(i => i.ServerPath == "Docs/b.txt").Reason);
        Assert.Equal(["a.txt"], Names(At("moved")));
    }

    [Fact]
    public async Task Overwriting_a_link_moves_the_link_aside_and_leaves_its_target()
    {
        File.WriteAllText(Path.Combine(Outside, "target.txt"), "kept");
        File.CreateSymbolicLink(At("a.txt"), Path.Combine(Outside, "target.txt"));
        _server.AddFile("a.txt", Bytes("server"));

        var report = await RunAsync(overwrite: true);

        var item = Assert.Single(report.Items);
        Assert.Equal((RestoreItemState.Done, ReplacedFileLocation.Renamed), (item.State, item.Replaced!.Location));
        Assert.Equal("server", File.ReadAllText(At("a.txt")));
        Assert.Null(new FileInfo(At("a.txt")).LinkTarget);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(Outside, "target.txt")));
        Assert.NotNull(new FileInfo(item.Replaced.Path!.Value).LinkTarget);
    }

    // Escenario: destino escribible por todos
    [Fact]
    public async Task A_destination_writable_by_others_does_not_start()
    {
        if (!OperatingSystem.IsLinux())
            return;
        File.SetUnixFileMode(Destination, (UnixFileMode)511);
        _server.AddFile("a.txt", Bytes("a"));

        var report = await RunAsync();

        Assert.Equal(new RestoreRejection(RestoreReasons.DestinationWritableByOthers, new LocalPath(Destination)), report.Rejection);
        Assert.Empty(_server.Downloads);
        Assert.Empty(Names(Destination));
    }

    [Fact]
    public async Task Running_again_after_a_cut_finishes_the_plan_of_the_database()
    {
        _server.AddFile("a.txt", Bytes("a"));
        var second = _server.AddFile("b.txt", Bytes("b"));
        _server.OnDownload = (version, _) => version == second.VersionId ? throw new HttpRequestException("cut") : null;
        var command = await CommandAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(command));
        _server.OnDownload = null;

        var report = await RunAsync(command);

        Assert.All(report.Items, i => Assert.Equal(RestoreItemState.Done, i.State));
        Assert.Single(_server.Listings);
        Assert.Equal(["a.txt", "b.txt"], Names(Destination));
        Assert.All(await _state.GetRestoreItemsAsync(command, Ct), i => Assert.Equal(RestoreItemState.Done, i.State));
    }
}
