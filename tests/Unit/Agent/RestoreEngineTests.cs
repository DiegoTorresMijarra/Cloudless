using System.Net;
using System.Text;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Restore;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public sealed class RestoreEngineTests
{
    private static readonly Guid Root = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Job = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Then = new(2020, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly Guid _command = Guid.NewGuid();
    private readonly FakeRestoreServer _server = new();
    private readonly RestoreStateFake _state = new();
    private InMemoryFileSystem _files = new();
    private InMemoryTrashBin _trash;
    private FaultyFileSystem _faulty;
    private IJobRunGate _gate = new JobRunGate();
    private ITrashBin? _trashOverride;
    private string _destination = "/home/user/restored";

    public RestoreEngineTests()
    {
        _files.AddDirectory(new LocalPath("/home/user"));
        _trash = new InMemoryTrashBin(_files);
        _faulty = new FaultyFileSystem(_files);
    }

    [Fact]
    public async Task Restores_into_a_new_folder_checked_and_with_the_source_date()
    {
        _server.AddFolder("docs");
        _server.AddFile("a.txt", Bytes("a"), Then);
        _server.AddFile("docs/b.txt", Bytes("bb"), Then.AddDays(1));
        _server.AddFile("docs/c.txt", Bytes("ccc"), Then.AddDays(2));
        _server.AddFolder("empty");

        var report = await RunAsync();

        Assert.Null(report.Rejection);
        Assert.All(report.Items, i => Assert.Equal((RestoreItemState.Done, (string?)null), (i.State, i.Reason)));
        Assert.Equal(["a", "bb", "ccc"], new[] { Text("a.txt")!, Text("docs/b.txt")!, Text("docs/c.txt")! });
        Assert.Equal(Then.AddDays(1), (await StatAsync("docs/b.txt"))!.LastWriteTimeUtc);
        Assert.NotNull(await StatAsync("empty"));
        Assert.All(_state.Items.Values, i => Assert.Equal(RestoreItemState.Done, i.State));
        Assert.Equal(["a.txt", "docs", "empty"], await ListAsync(_destination));
        Assert.True(_server.Listings.Single().Recursive);
    }

    [Fact]
    public async Task An_existing_file_is_kept_without_overwrite_and_not_downloaded()
    {
        Write("a.txt", "local");
        _server.AddFile("a.txt", Bytes("server"));

        var report = await RunAsync();

        var item = Assert.Single(report.Items);
        Assert.Equal((RestoreItemState.Skipped, RestoreReasons.Exists), (item.State, item.Reason));
        Assert.Equal("local", Text("a.txt"));
        Assert.Empty(_server.Downloads);
    }

    [Fact]
    public async Task A_file_with_the_same_content_counts_as_restored()
    {
        Write("a.txt", "same");
        _server.AddFile("a.txt", Bytes("same"));

        var report = await RunAsync(overwrite: true);

        Assert.Equal(RestoreItemState.Done, Assert.Single(report.Items).State);
        Assert.Empty(_server.Downloads);
        Assert.Empty(_trash.Trashed);
    }

    [Fact]
    public async Task Overwrite_leaves_the_previous_file_in_the_trash()
    {
        Write("a.txt", "local");
        _server.AddFile("a.txt", Bytes("server"));

        var report = await RunAsync(overwrite: true);

        var item = Assert.Single(report.Items);
        Assert.Equal(RestoreItemState.Done, item.State);
        Assert.Equal(new ReplacedFile(ReplacedFileLocation.Trash, null), item.Replaced);
        Assert.Equal([At("a.txt")], _trash.Trashed);
        Assert.Equal("server", Text("a.txt"));
    }

    [Theory]
    [InlineData("no trash")]
    [InlineData("trash says nothing there")]
    [InlineData("trash fails")]
    [InlineData("trash lies")]
    public async Task Without_a_working_trash_the_previous_file_is_renamed(string failure)
    {
        Write("a.txt", "local");
        _server.AddFile("a.txt", Bytes("server"));
        _trashOverride = new BrokenTrash(failure);

        var report = await RunAsync(overwrite: true);

        var item = Assert.Single(report.Items);
        Assert.Equal(RestoreItemState.Done, item.State);
        Assert.Equal(ReplacedFileLocation.Renamed, item.Replaced!.Location);
        Assert.Equal("a.txt.dc-replaced-20260102-030405", item.Replaced.Path!.Name);
        Assert.Equal("local", Text("a.txt.dc-replaced-20260102-030405"));
        Assert.Equal("server", Text("a.txt"));
    }

    [Fact]
    public async Task An_altered_content_is_retried_once_and_never_gets_the_final_name()
    {
        _server.AddFile("a.txt", Bytes("server"));
        _server.OnDownload = (_, _) => new MemoryStream(Bytes("SERVER"));

        var report = await RunAsync();

        var item = Assert.Single(report.Items);
        Assert.Equal((RestoreItemState.Failed, RestoreReasons.HashMismatch), (item.State, item.Reason));
        Assert.Equal(2, _server.Downloads.Count);
        Assert.Empty(await ListAsync(_destination));
    }

    [Theory]
    [InlineData("SERVER")]
    [InlineData("short")]
    [InlineData("server and more")]
    public async Task Overwrite_does_not_touch_the_original_until_the_download_is_verified(string served)
    {
        Write("a.txt", "local");
        _server.AddFile("a.txt", Bytes("server"));
        _server.OnDownload = (_, offset) => new MemoryStream(offset < served.Length ? Bytes(served[(int)offset..]) : []);

        var report = await RunAsync(overwrite: true);

        Assert.Equal(RestoreItemState.Failed, Assert.Single(report.Items).State);
        Assert.Equal("local", Text("a.txt"));
        Assert.Empty(_trash.Trashed);
        Assert.Equal(["a.txt"], await ListAsync(_destination));
    }

    [Fact]
    public async Task A_file_that_appears_during_the_download_is_not_overwritten()
    {
        _files.AddDirectory(new LocalPath(_destination));
        _server.AddFile("a.txt", Bytes("server"));
        _server.OnDownload = (_, _) =>
        {
            Write("a.txt", "just created");
            return null;
        };

        var report = await RunAsync();

        var item = Assert.Single(report.Items);
        Assert.Equal((RestoreItemState.Skipped, RestoreReasons.Exists), (item.State, item.Reason));
        Assert.Equal("just created", Text("a.txt"));
        Assert.Equal(["a.txt"], await ListAsync(_destination));
    }

    [Fact]
    public async Task Nothing_is_written_through_a_link_in_the_destination()
    {
        _files.AddDirectory(new LocalPath("/elsewhere"));
        _files.AddLink(At("Docs"), new LocalPath("/elsewhere"));
        _server.AddFolder("Docs");
        _server.AddFile("Docs/a.txt", Bytes("a"));
        _server.AddFile("Docs/sub/b.txt", Bytes("b"));
        _server.AddFile("ok.txt", Bytes("ok"));

        var report = await RunAsync();

        Assert.All(report.Items.Where(i => i.ServerPath.StartsWith("Docs", StringComparison.Ordinal)),
            i => Assert.Equal((RestoreItemState.Failed, RestoreReasons.ReparsePointInPath), (i.State, i.Reason)));
        Assert.Empty(await ListAsync("/elsewhere"));
        Assert.Equal("ok", Text("ok.txt"));
    }

    [Theory]
    [InlineData("writable", RestoreReasons.DestinationWritableByOthers)]
    [InlineData("link", RestoreReasons.ReparsePointInPath)]
    [InlineData("file", RestoreReasons.NotADirectory)]
    public async Task An_unsafe_destination_does_not_start(string kind, string reason)
    {
        var destination = new LocalPath(_destination);
        if (kind == "link")
            _files.AddLink(destination, new LocalPath("/home/user"));
        else if (kind == "file")
            _files.WriteFile(destination, []);
        else
        {
            _files.AddDirectory(destination);
            _files.MakeWritableByOthers(destination);
        }

        _server.AddFile("a.txt", Bytes("a"));

        foreach (var dryRun in new[] { true, false })
        {
            var report = await RunAsync(dryRun: dryRun);

            Assert.Equal(new RestoreRejection(reason, destination), report.Rejection);
            Assert.Empty(_server.Downloads);
        }
    }

    [Fact]
    public async Task A_hostile_name_stays_inside_the_destination_and_is_reported()
    {
        _files = new InMemoryFileSystem(PathRules.Windows);
        _trash = new InMemoryTrashBin(_files);
        _faulty = new FaultyFileSystem(_files);
        _destination = @"C:\Users\ana\restored";
        _files.AddDirectory(new LocalPath(@"C:\Users\ana"));
        _server.AddFile(@"..\..\evil.txt", Bytes("x"));
        _server.AddFile("../up.txt", Bytes("y"));

        var report = await RunAsync();

        Assert.All(report.Items, i => Assert.Equal(RestoreItemState.Done, i.State));
        Assert.Equal([".._.._evil.txt", "__"], await ListAsync(_destination));
        Assert.Equal(["up.txt"], await ListAsync(_destination + @"\__"));
        Assert.Contains(report.Items, i => i.LocalPath!.Name == ".._.._evil.txt" && i.ServerPath == @"..\..\evil.txt");
        Assert.Equal(["restored"], await ListAsync(@"C:\Users\ana"));
    }

    [Fact]
    public async Task Names_that_collide_get_a_number()
    {
        _files = new InMemoryFileSystem(PathRules.Windows);
        _trash = new InMemoryTrashBin(_files);
        _faulty = new FaultyFileSystem(_files);
        _destination = @"C:\restored";
        _server.AddFile("A.txt", Bytes("upper"));
        _server.AddFile("a.txt", Bytes("lower"));
        _server.AddFile("b\u00e9.txt", Bytes("composed"));
        _server.AddFile("be\u0301.txt", Bytes("decomposed"));
        _server.AddFile("c.txt", Bytes("old"), trashed: true);
        _server.AddFile("c.txt", Bytes("live"));

        var report = await RunAsync(overwrite: true, includeTrash: true);

        Assert.All(report.Items, i => Assert.Equal(RestoreItemState.Done, i.State));
        Assert.Equal("upper", Text("A.txt"));
        Assert.Equal("lower", Text("a (1).txt"));
        Assert.Equal("live", Text("c.txt"));
        Assert.Equal("old", Text("c (1).txt"));
        Assert.Equal(6, (await ListAsync(_destination)).Count);
        Assert.Empty(_trash.Trashed);
    }

    [Fact]
    public async Task In_place_marks_the_index_so_the_next_backup_does_not_propose_it()
    {
        ConfigureJob();
        _state.Index.Add(new IndexEntry(Job, "Docs", "a.txt", 3, Then, "old", null, IndexEntryState.Confirmed, null, Guid.NewGuid(), Then));
        Write("/home/user/Docs/a.txt", "new");
        _server.AddFile("sub/b.txt", Bytes("b"), Then);
        _server.AddFile("a.txt", Bytes("version one"), Then);

        var report = await RunAsync(path: "Docs", inPlace: true, overwrite: true);

        Assert.All(report.Items, i => Assert.Equal(RestoreItemState.Done, i.State));
        Assert.Equal("version one", Text("/home/user/Docs/a.txt"));
        var entry = _state.Index.Single(e => e.RelativePath == "a.txt");
        Assert.Equal(
            (IndexEntryState.Confirmed, 11L, Then, FakeRestoreServer.Hash(Bytes("version one"))[ContentHash.Prefix.Length..]),
            (entry.State, entry.Size, entry.MTimeUtc, entry.Sha256));
        Assert.Equal((await StatAsync("/home/user/Docs/a.txt"))!.FileId, entry.FileIdentity);
        Assert.Contains(_state.Index, e => e.RelativePath == "sub/b.txt" && e.State == IndexEntryState.Confirmed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_edited_while_it_is_compared_is_not_taken_for_the_restored_one(bool overwrite)
    {
        ConfigureJob();
        Write("/home/user/Docs/a.txt", "same");
        _server.AddFile("a.txt", Bytes("same"), Then);
        _trashOverride = new BrokenTrash("no trash");
        var edits = 0;
        _faulty.Reading = path =>
        {
            if (edits++ == 0)
                _files.WriteFile(path, Bytes("edit"));
        };

        var report = await RunAsync(path: "Docs", inPlace: true, overwrite: overwrite);

        var item = Assert.Single(report.Items);
        if (overwrite)
        {
            Assert.Equal((RestoreItemState.Done, ReplacedFileLocation.Renamed), (item.State, item.Replaced?.Location));
            Assert.Equal("same", Text("/home/user/Docs/a.txt"));
            Assert.Equal("edit", Text(item.Replaced!.Path!.Value));
            Assert.Equal(Then, Assert.Single(_state.Index).MTimeUtc);
        }
        else
        {
            Assert.Equal((RestoreItemState.Skipped, RestoreReasons.Exists), (item.State, item.Reason));
            Assert.Equal("edit", Text("/home/user/Docs/a.txt"));
            Assert.Empty(_state.Index);
        }
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("same size, another date")]
    public async Task A_file_that_changes_right_after_it_is_placed_is_not_marked_in_the_index(string change)
    {
        ConfigureJob();
        _server.AddFile("a.txt", Bytes("restored"), Then);
        _faulty.Committed = path =>
        {
            if (change == "edited")
                _files.WriteFile(path, Bytes("edited by the user"));
            else
                _files.SetLastWriteTime(path, Then.AddSeconds(1));
        };

        var report = await RunAsync(path: "Docs", inPlace: true);

        Assert.Equal(RestoreItemState.Done, Assert.Single(report.Items).State);
        Assert.Empty(_state.Index);
    }

    [Fact]
    public async Task What_is_edited_while_the_download_runs_is_kept_aside()
    {
        ConfigureJob();
        Write("/home/user/Docs/a.txt", "old");
        _server.AddFile("a.txt", Bytes("restored"), Then);
        _trashOverride = new BrokenTrash("no trash");
        _faulty.CreatingTemp = _ => Write("/home/user/Docs/a.txt", "edited meanwhile");

        var report = await RunAsync(path: "Docs", inPlace: true, overwrite: true);

        var item = Assert.Single(report.Items);
        Assert.Equal("edited meanwhile", Text(item.Replaced!.Path!.Value));
        Assert.Equal("restored", Text("/home/user/Docs/a.txt"));
    }

    [Fact]
    public async Task In_place_of_a_single_file_source_goes_to_the_file_of_the_source()
    {
        ConfigureJob(("Notes", "/home/user/notes.txt"));
        _server.AddFile("", Bytes("notes"), Then);

        var report = await RunAsync(path: "Notes/notes.txt", inPlace: true);

        Assert.Equal(RestoreItemState.Done, Assert.Single(report.Items).State);
        Assert.Equal("notes", Text("/home/user/notes.txt"));
        Assert.Equal("notes.txt", Assert.Single(_state.Index).RelativePath);
    }

    [Fact]
    public async Task In_place_of_a_path_of_no_job_fails_and_writes_nothing()
    {
        ConfigureJob();
        _server.AddFile("Photos/a.jpg", Bytes("a"));

        var report = await RunAsync(path: "", inPlace: true);

        var item = Assert.Single(report.Items);
        Assert.Equal((RestoreItemState.Failed, RestoreReasons.SourceNotConfigured), (item.State, item.Reason));
        Assert.Empty(_server.Downloads);
    }

    [Fact]
    public async Task A_folder_of_the_user_is_not_marked_in_the_index()
    {
        ConfigureJob();
        _destination = "/home/user/Docs/restored";
        _server.AddFile("a.txt", Bytes("a"));

        await RunAsync(path: "Docs");

        Assert.Empty(_state.Index);
    }

    [Fact]
    public async Task In_place_waits_for_the_run_of_the_job_and_holds_it_until_the_end()
    {
        ConfigureJob();
        var gate = new JobRunGate();
        var run = gate.TryEnter(Job)!;
        var refused = 0;
        _gate = new ObservedGate(gate, () =>
        {
            Assert.Empty(_server.Downloads);
            if (++refused == 3)
                run.Dispose();
        });
        var heldDuringDownload = false;
        _server.OnDownload = (_, _) =>
        {
            heldDuringDownload = gate.TryEnter(Job) is null;
            return null;
        };
        _server.AddFile("a.txt", Bytes("a"));

        var report = await RunAsync(path: "Docs", inPlace: true);

        Assert.Equal(RestoreItemState.Done, Assert.Single(report.Items).State);
        Assert.Equal(3, refused);
        Assert.True(heldDuringDownload);
        Assert.NotNull(gate.TryEnter(Job));
    }

    [Theory]
    [InlineData("disk full", RestoreReasons.DiskFull)]
    [InlineData("no permission", RestoreReasons.AccessDenied)]
    [InlineData("other", RestoreReasons.WriteFailed)]
    public async Task A_file_that_cannot_be_written_fails_and_the_others_continue(string failure, string reason)
    {
        Write("a.txt", "local");
        _server.AddFile("a.txt", Bytes("server"));
        _server.AddFile("sub/b.txt", Bytes("b"));
        _faulty.CreatingTemp = dir =>
        {
            if (dir.Path.Name == "restored")
                throw failure switch
                {
                    "disk full" => new IOException("No space left on device", 28),
                    "no permission" => new UnauthorizedAccessException("denied"),
                    _ => new IOException("broken"),
                };
        };

        var report = await RunAsync(overwrite: true);

        var failed = report.Items.Single(i => i.ServerPath == "a.txt");
        Assert.Equal((RestoreItemState.Failed, reason), (failed.State, failed.Reason));
        Assert.Equal("local", Text("a.txt"));
        Assert.Equal("b", Text("sub/b.txt"));
    }

    [Fact]
    public async Task A_missing_version_fails_that_file_only()
    {
        var gone = _server.AddFile("a.txt", Bytes("a"));
        _server.Content.Remove(gone.VersionId!.Value);
        _server.AddFile("b.txt", Bytes("b"));

        var report = await RunAsync();

        Assert.Equal(
            [("a.txt", RestoreItemState.Failed, RestoreReasons.VersionNotFound), ("b.txt", RestoreItemState.Done, null)],
            report.Items.Select(i => (i.ServerPath, i.State, i.Reason)));
    }

    [Fact]
    public async Task A_busy_server_is_asked_again()
    {
        _server.AddFile("a.txt", Bytes("a"));
        var busy = true;
        _server.OnDownload = (_, _) =>
        {
            if (!busy)
                return null;
            busy = false;
            throw FakeRestoreServer.Error(HttpStatusCode.TooManyRequests, "too_many_downloads", TimeSpan.Zero);
        };

        var report = await RunAsync();

        Assert.Equal(RestoreItemState.Done, Assert.Single(report.Items).State);
        Assert.Equal(2, _server.Downloads.Count);
    }

    [Fact]
    public async Task A_cut_download_resumes_from_where_it_was()
    {
        _server.AddFile("a.txt", Bytes("0123456789"));
        _server.OnDownload = (_, offset) => offset == 0 ? new CutStream(Bytes("0123")) : null;

        var report = await RunAsync();

        Assert.Equal(RestoreItemState.Done, Assert.Single(report.Items).State);
        Assert.Equal([0L, 4L], _server.Downloads.Select(d => d.Offset));
        Assert.Equal("0123456789", Text("a.txt"));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(30, 4)]
    public async Task Downloads_run_in_parallel_up_to_the_limit(int published, int expected)
    {
        for (var i = 0; i < 12; i++)
            _server.AddFile($"f{i:00}.txt", Bytes("x" + i));

        var report = await RunAsync(downloads: published);

        Assert.Equal(12, report.Items.Count(i => i.State == RestoreItemState.Done));
        Assert.InRange(_server.MaxParallelDownloads, 1, expected);
    }

    [Fact]
    public async Task A_dry_run_tells_what_would_happen_and_writes_nothing()
    {
        Write("a.txt", "local");
        _server.AddFile("a.txt", Bytes("server"));
        _server.AddFile("b.txt", Bytes("b"));

        var kept = await RunAsync(dryRun: true);
        var overwritten = await RunAsync(dryRun: true, overwrite: true);

        Assert.Equal(
            [(RestoreItemState.Skipped, RestoreReasons.Exists), (RestoreItemState.Pending, null)],
            kept.Items.Select(i => (i.State, i.Reason)));
        Assert.Equal(
            [(RestoreItemState.Pending, RestoreReasons.Exists), (RestoreItemState.Pending, null)],
            overwritten.Items.Select(i => (i.State, i.Reason)));
        Assert.Empty(_server.Downloads);
        Assert.Empty(_state.Items);
        Assert.Equal(["a.txt"], await ListAsync(_destination));
    }

    [Fact]
    public async Task Running_again_after_a_cut_resumes_the_same_plan()
    {
        _server.AddFile("a.txt", Bytes("a"));
        var second = _server.AddFile("b.txt", Bytes("b"));
        _server.OnDownload = (version, _) =>
            version == second.VersionId ? throw new HttpRequestException("cut") : null;
        await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(downloads: 1));
        _server.OnDownload = null;
        _server.Downloads.Clear();
        _server.AddFile("later.txt", Bytes("later"));

        var report = await RunAsync();

        Assert.Equal(["a.txt", "b.txt"], report.Items.Select(i => i.ServerPath));
        Assert.All(report.Items, i => Assert.Equal(RestoreItemState.Done, i.State));
        Assert.Equal([second.VersionId!.Value], _server.Downloads.Select(d => d.VersionId));
        Assert.Single(_server.Listings);
        Assert.Equal(["a.txt", "b.txt"], await ListAsync(_destination));
    }

    [Fact]
    public async Task Resuming_deletes_only_the_temporaries_of_this_restore()
    {
        _server.AddFile("a.txt", Bytes("a"));
        Write(".dc-restore-orphan.tmp", "half");
        Write(".dc-restore-mine.tmp", "of the user");
        _state.Config[$"restoreTemp:{_command:D}:0"] =
            JsonSerializer.Serialize(new { dir = _destination, name = ".dc-restore-orphan.tmp" });
        _state.Items[(_command, 0)] = new RestoreItem(
            _command, 0, "a.txt", Guid.NewGuid(), _server.Content.Keys.Single(), FakeRestoreServer.Hash(Bytes("a")), 1, Then,
            At("a.txt").Value, RestoreItemState.Pending, null);

        await RunAsync();

        Assert.Equal([".dc-restore-mine.tmp", "a.txt"], await ListAsync(_destination));
        Assert.Empty(_state.Config);
    }

    [Fact]
    public async Task A_past_version_of_a_file_is_restored_by_its_id()
    {
        var file = _server.AddFile("", Bytes("current"), Then);
        var old = Guid.NewGuid();
        _server.Content[old] = Bytes("old");
        _server.Versions[file.NodeId] = [new(old, 3, FakeRestoreServer.Hash(Bytes("old")), Then, Then, false, Guid.NewGuid())];

        var report = await RunAsync(path: "Docs/a.txt", versionId: old);

        Assert.Equal(RestoreItemState.Done, Assert.Single(report.Items).State);
        Assert.Equal("old", Text("a.txt"));
        var missing = await RunAsync(path: "Docs/a.txt", versionId: Guid.NewGuid(), command: Guid.NewGuid());
        Assert.Equal(RestoreReasons.VersionNotFound, missing.Rejection!.Reason);
    }

    [Fact]
    public void The_default_folder_carries_the_date() =>
        Assert.Equal(
            "DeviceCloud-Restore-20260102-030405",
            RestoreEngine.DefaultFolderName(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1))));

    private Task<RestoreReport> RunAsync(
        string path = "",
        bool inPlace = false,
        bool overwrite = false,
        bool dryRun = false,
        bool includeTrash = false,
        int downloads = 4,
        Guid? versionId = null,
        Guid? command = null)
    {
        var time = new FixedTime(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var engine = new RestoreEngine(
            _server, _faulty, _trashOverride ?? _trash, _state, _gate, time,
            new RestoreEngineOptions { RetryDelay = TimeSpan.Zero, GatePollInterval = TimeSpan.Zero });
        RestoreTarget target = inPlace ? new RestoreTarget.InPlace() : new RestoreTarget.Folder(new LocalPath(_destination));
        return engine.RunAsync(
            new RestoreRequest(command ?? _command, Root, path, target)
            {
                Overwrite = overwrite,
                DryRun = dryRun,
                IncludeTrash = includeTrash,
                MaxConcurrentDownloads = downloads,
                VersionId = versionId,
            },
            CancellationToken.None);
    }

    private void ConfigureJob(params (string Name, string Path)[] sources)
    {
        if (sources.Length == 0)
            sources = [("Docs", "/home/user/Docs")];
        var job = new AgentJob(
            Job, "job", 1, true, Root, DeleteMode.Propagate,
            new AgentSchedule(ScheduleKind.Interval, 60, null, "Europe/Madrid", false, false),
            sources.Select(s => new AgentJobSource(s.Name, s.Path, null)).ToList(), null, false);
        _state.Jobs.Add(new JobCopy(Job, 1, true, JsonSerializer.Serialize(job, ProtocolJson.Options), Then));
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private LocalPath At(string relative) =>
        relative.StartsWith('/')
            ? new LocalPath(relative)
            : relative.Split('/').Aggregate(new LocalPath(_destination), (path, name) => path.Append(name));

    private void Write(string relative, string text) => _files.WriteFile(At(relative), Bytes(text));

    private string? Text(string relative) => _files.ReadFile(At(relative)) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private Task<FsEntry?> StatAsync(string relative) => _files.StatAsync(At(relative), CancellationToken.None);

    private async Task<List<string>> ListAsync(string folder)
    {
        var names = new List<string>();
        if (await _files.StatAsync(new LocalPath(folder), CancellationToken.None) is not null)
        {
            await foreach (var entry in _files.EnumerateAsync(new LocalPath(folder), CancellationToken.None))
                names.Add(entry.Name);
        }

        return [.. names.Order(StringComparer.Ordinal)];
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ObservedGate(IJobRunGate inner, Action refused) : IJobRunGate
    {
        public IDisposable? TryEnter(Guid jobId)
        {
            var lease = inner.TryEnter(jobId);
            if (lease is null)
                refused();
            return lease;
        }
    }

    private sealed class BrokenTrash(string failure) : ITrashBin
    {
        public Task<TrashResult> MoveToTrashAsync(LocalPath path, CancellationToken ct) => failure switch
        {
            "no trash" => Task.FromResult(TrashResult.NotAvailable),
            "trash says nothing there" => throw new FileNotFoundException("gone", path.Value),
            "trash fails" => throw new IOException("trash"),
            // Says that it moved the file but left it where it was.
            _ => Task.FromResult(TrashResult.Moved),
        };
    }

    private sealed class CutStream(byte[] head) : MemoryStream(head, writable: false)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position < Length ? base.ReadAsync(buffer, cancellationToken) : throw new IOException("cut");

        public override int Read(byte[] buffer, int offset, int count) =>
            Position < Length ? base.Read(buffer, offset, count) : throw new IOException("cut");
    }
}
