using System.Text;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>The safeguards against taking as deleted what is only out of reach (agente-pc.md 4.7).</summary>
public sealed class SafeSourceScannerTests
{
    private const string Source = "/mnt/disk/photos";
    private static readonly Guid Job = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DeviceRoot = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Then = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly VolumeInfo DiskA = new("ext4", "uuid-a", false, true);
    private static readonly VolumeInfo DiskB = new("ext4", "uuid-b", false, true);

    private readonly InMemoryFileSystem _files = new();
    private readonly FaultyFileSystem _faulty;
    private readonly FakeProcessEnvironment _environment = new();
    private readonly List<IndexEntry> _index = [];
    private SourceState? _state;
    private DeleteMode _deleteMode = DeleteMode.Propagate;
    private AgentFilters? _filters;
    private ScanLimits _limits = new(1_000);
    private string _clientPath = Source;
    private int _generation = 1;

    public SafeSourceScannerTests()
    {
        _faulty = new FaultyFileSystem(_files);
        _files.AddDirectory(new LocalPath("/mnt/disk"));
        _files.Mount(new LocalPath("/mnt/disk"), DiskA);
        _files.AddDirectory(new LocalPath(Source));
    }

    // ---- probe of the root

    [Fact]
    public async Task The_first_complete_scan_establishes_the_baseline()
    {
        Write("a.txt");

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Ok, result.State.LastProbe);
        Assert.Equal(BaselineState.Established, result.State.Baseline);
        Assert.Equal("uuid-a", result.State.RootIdentity?.VolumeId);
        Assert.True(result.State.LastScanComplete);
        Assert.NotNull(result.State.LastScanAt);
        Assert.Equal(["a.txt"], result.Candidates.Select(c => c.RelativePath));
        Assert.Empty(result.DeletionCandidates);
        Assert.Empty(result.Issues);
        Assert.Null(result.Note);
    }

    [Fact]
    public async Task With_a_baseline_only_the_deleted_file_is_a_candidate()
    {
        var names = Enumerable.Range(0, 10).Select(i => $"{i}.txt").ToArray();
        await BaselineAsync(names);
        _files.Remove(At("3.txt"));

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Ok, result.State.LastProbe);
        Assert.Equal(["3.txt"], Deleted(result));
        Assert.Empty(result.ForgottenPaths);
        Assert.Empty(result.Candidates);
        Assert.Equal(9, result.SeenPaths.Count);
    }

    [Theory]
    [InlineData("missing", true, SourceProbeState.NotFound, ClientIssueCodes.SourceNotFound)]
    [InlineData("missing", false, SourceProbeState.NotFound, ClientIssueCodes.SourceNotFound)]
    [InlineData("volume unmounted", true, SourceProbeState.NotFound, ClientIssueCodes.SourceNotFound)]
    [InlineData("network", true, SourceProbeState.Unsupported, ClientIssueCodes.SourceUnsupported)]
    [InlineData("network", false, SourceProbeState.Unsupported, ClientIssueCodes.SourceUnsupported)]
    [InlineData("unc", true, SourceProbeState.Unsupported, ClientIssueCodes.SourceUnsupported)]
    [InlineData("unc", false, SourceProbeState.Unsupported, ClientIssueCodes.SourceUnsupported)]
    [InlineData("empty mount point", true, SourceProbeState.SuspiciousEmpty, ClientIssueCodes.SourceSuspiciousEmpty)]
    [InlineData("empty mount point", false, SourceProbeState.SuspiciousEmpty, ClientIssueCodes.SourceSuspiciousEmpty)]
    [InlineData("io error", true, SourceProbeState.Error, ClientIssueCodes.Unreadable)]
    [InlineData("io error", false, SourceProbeState.Error, ClientIssueCodes.Unreadable)]
    [InlineData("access denied", true, SourceProbeState.Error, ClientIssueCodes.Unreadable)]
    [InlineData("timeout", true, SourceProbeState.Error, ClientIssueCodes.Unreadable)]
    [InlineData("root is a link", true, SourceProbeState.Error, ClientIssueCodes.SymlinkSkipped)]
    public async Task A_root_that_cannot_be_trusted_is_not_scanned_and_nothing_changes(
        string condition, bool baseline, SourceProbeState expected, string code)
    {
        Write("a.txt");
        Write("b.txt");
        if (baseline)
            await BaselineAsync("a.txt", "b.txt");
        else
            Confirm("a.txt", "b.txt");
        var before = _state;
        _files.Remove(At("a.txt"));
        switch (condition)
        {
            case "missing":
                _files.Remove(new LocalPath(Source));
                break;
            case "volume unmounted":
                _files.Unmount(new LocalPath("/mnt/disk"));
                break;
            case "network":
                _faulty.OnProbe = (_, p) => p with { Volume = p.Volume! with { FileSystemType = "cifs", IsNetwork = true } };
                break;
            case "unc":
                _clientPath = @"\\nas\photos";
                if (_state is not null)
                    before = _state = _state with { ClientPath = _clientPath };
                break;
            case "empty mount point":
                _files.Unmount(new LocalPath("/mnt/disk"));
                _clientPath = "/mnt/disk";
                if (_state is not null)
                    before = _state = _state with { ClientPath = _clientPath };
                break;
            case "io error":
                _faulty.OnProbe = (_, _) => throw new IOException("device not ready");
                break;
            case "access denied":
                _faulty.OnProbe = (_, _) => throw new UnauthorizedAccessException();
                break;
            case "timeout":
                _faulty.OnProbe = (_, _) => throw new OperationCanceledException();
                break;
            case "root is a link":
                _faulty.OnProbe = (_, p) => p with { Type = FsEntryType.Link };
                break;
        }

        var result = await ScanAsync();

        Assert.Equal(expected, result.State.LastProbe);
        Assert.Equal([new ScanIssue(code, "")], result.Issues);
        Assert.Equal(before?.Baseline ?? BaselineState.None, result.State.Baseline);
        Assert.Equal(before?.RootIdentity, result.State.RootIdentity);
        Assert.Empty(result.Candidates);
        Assert.Empty(result.DeletionCandidates);
        Assert.Empty(result.ForgottenPaths);
        Assert.Empty(result.SeenPaths);
    }

    [Theory]
    [InlineData("another volume")]
    [InlineData("folder recreated")]
    [InlineData("identity unknown")]
    public async Task A_changed_root_is_sent_again_without_deletions_and_rebuilds_the_baseline(string change)
    {
        await BaselineAsync("a.txt", "b.txt");
        var before = _state!.RootIdentity;
        switch (change)
        {
            case "another volume":
                _files.Unmount(new LocalPath("/mnt/disk"));
                _files.Mount(new LocalPath("/mnt/disk"), DiskB);
                _files.AddDirectory(new LocalPath(Source));
                Write("c.txt");
                break;
            case "folder recreated":
                _files.Remove(new LocalPath(Source));
                _files.AddDirectory(new LocalPath(Source));
                Write("c.txt");
                break;
            case "identity unknown":
                _files.Remove(At("a.txt"));
                _files.Remove(At("b.txt"));
                Write("c.txt");
                _faulty.OnProbe = (_, p) => p with { Identity = null };
                break;
        }

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Changed, result.State.LastProbe);
        Assert.Equal([new ScanIssue(ClientIssueCodes.SourceChanged, "")], result.Issues);
        Assert.Equal(["c.txt"], result.Candidates.Select(c => c.RelativePath));
        Assert.Empty(result.DeletionCandidates);
        Assert.Equal(["a.txt", "b.txt"], result.ForgottenPaths);
        if (change == "identity unknown")
        {
            Assert.Equal(BaselineState.None, result.State.Baseline);
            Assert.Null(result.State.RootIdentity);
        }
        else
        {
            Assert.Equal(BaselineState.Established, result.State.Baseline);
            Assert.NotEqual(before, result.State.RootIdentity);
        }
    }

    [Fact]
    public async Task A_changed_root_that_cannot_be_read_whole_leaves_no_baseline()
    {
        await BaselineAsync("a.txt");
        _files.Unmount(new LocalPath("/mnt/disk"));
        _files.Mount(new LocalPath("/mnt/disk"), DiskB);
        _files.AddDirectory(At("locked"));
        _files.DenyRead(At("locked"));
        Write("c.txt");

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Changed, result.State.LastProbe);
        Assert.Equal(BaselineState.None, result.State.Baseline);
        Assert.Null(result.State.RootIdentity);
        Assert.Equal(["c.txt"], result.Candidates.Select(c => c.RelativePath));
        Assert.Empty(result.DeletionCandidates);
    }

    [Fact]
    public async Task Where_file_ids_are_not_stable_only_the_volume_identifies_the_root()
    {
        _faulty.OnProbe = (_, p) => p with { Volume = p.Volume! with { FileIdentityStable = false } };
        await BaselineAsync("a.txt", "b.txt");
        _files.Remove(new LocalPath(Source));
        _files.AddDirectory(new LocalPath(Source));
        Write("a.txt");

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Ok, result.State.LastProbe);
        Assert.Equal(["b.txt"], Deleted(result));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_folder_found_empty_over_a_baseline_with_files_is_suspicious(bool alsoAnotherVolume)
    {
        await BaselineAsync("a.txt", "b.txt");
        var before = _state!;
        if (alsoAnotherVolume)
        {
            _files.Unmount(new LocalPath("/mnt/disk"));
            _files.Mount(new LocalPath("/mnt/disk"), DiskB);
            _files.AddDirectory(new LocalPath(Source));
        }
        else
        {
            _files.Remove(At("a.txt"));
            _files.Remove(At("b.txt"));
        }

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.SuspiciousEmpty, result.State.LastProbe);
        Assert.Equal([new ScanIssue(ClientIssueCodes.SourceSuspiciousEmpty, "")], result.Issues);
        Assert.Equal(before.Baseline, result.State.Baseline);
        Assert.Equal(before.RootIdentity, result.State.RootIdentity);
        Assert.Empty(result.DeletionCandidates);
        Assert.Empty(result.ForgottenPaths);
        Assert.NotNull(result.Note);
        Assert.Equal(SafeSourceScanner.NoteKey(Job, "Docs"), result.Note.Key);
        Assert.Equal(StatusSeverity.Warning, result.Note.Severity);
        Assert.Contains("papelera", result.Note.Json, StringComparison.Ordinal);
        Assert.Contains("PWA", result.Note.Json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_folder_without_a_baseline_is_just_empty()
    {
        Confirm("a.txt");

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Ok, result.State.LastProbe);
        Assert.Equal(BaselineState.Established, result.State.Baseline);
        Assert.Empty(result.DeletionCandidates);
        Assert.Equal(["a.txt"], result.ForgottenPaths);
    }

    [Fact]
    public async Task A_folder_with_only_an_empty_folder_left_is_not_suspicious()
    {
        await BaselineAsync("a.txt");
        _files.Remove(At("a.txt"));
        _files.AddDirectory(At("empty"));

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Ok, result.State.LastProbe);
        Assert.Equal(["a.txt"], Deleted(result));
    }

    // ---- the root changes while it is scanned

    [Theory]
    [InlineData("unmounted", SourceProbeState.NotFound, ClientIssueCodes.SourceNotFound)]
    [InlineData("removed", SourceProbeState.NotFound, ClientIssueCodes.SourceNotFound)]
    [InlineData("another volume", SourceProbeState.Changed, ClientIssueCodes.SourceChanged)]
    [InlineData("second probe fails", SourceProbeState.Error, ClientIssueCodes.Unreadable)]
    [InlineData("became network", SourceProbeState.Unsupported, ClientIssueCodes.SourceUnsupported)]
    public async Task A_root_that_is_not_the_same_after_the_scan_gives_nothing(
        string change, SourceProbeState expected, string code)
    {
        await BaselineAsync("a.txt", "b.txt");
        var before = _state!;
        _files.Remove(At("a.txt"));
        Write("new.txt");
        _files.Enumerating = _ =>
        {
            _files.Enumerating = null;
            switch (change)
            {
                case "unmounted":
                    _files.Unmount(new LocalPath("/mnt/disk"));
                    break;
                case "removed":
                    _files.Remove(new LocalPath(Source));
                    break;
                case "second probe fails":
                    _faulty.OnProbe = (_, _) => throw new IOException();
                    break;
                case "became network":
                    _faulty.OnProbe = (_, p) => p with { Volume = p.Volume! with { IsNetwork = true } };
                    break;
                default:
                    _files.Unmount(new LocalPath("/mnt/disk"));
                    _files.Mount(new LocalPath("/mnt/disk"), DiskB);
                    _files.AddDirectory(new LocalPath(Source));
                    break;
            }
        };

        var result = await ScanAsync();

        Assert.Equal(expected, result.State.LastProbe);
        Assert.Contains(new ScanIssue(code, ""), result.Issues);
        Assert.False(result.State.LastScanComplete);
        Assert.Equal(before.Baseline, result.State.Baseline);
        Assert.Equal(before.RootIdentity, result.State.RootIdentity);
        Assert.Empty(result.Candidates);
        Assert.Empty(result.SeenPaths);
        Assert.Empty(result.DeletionCandidates);
        Assert.Empty(result.ForgottenPaths);
    }

    // ---- candidates

    [Theory]
    [InlineData("excluded")]
    [InlineData("too large")]
    [InlineData("became a link")]
    [InlineData("folder excluded")]
    public async Task What_no_longer_takes_part_is_forgotten_and_not_deleted(string reason)
    {
        Write("logs/a.log");
        await BaselineAsync("logs/a.log", "b.txt", "gone.txt");
        _files.Remove(At("gone.txt"));
        switch (reason)
        {
            case "excluded":
                _filters = new AgentFilters([], ["**/*.log"], null, false);
                break;
            case "too large":
                _limits = new ScanLimits(2);
                Write("logs/a.log", "abc", Then.AddMinutes(1));
                break;
            case "became a link":
                _files.Remove(At("logs/a.log"));
                _files.AddLink(At("logs/a.log"), At("b.txt"));
                break;
            default:
                _filters = new AgentFilters([], ["logs/"], null, false);
                break;
        }

        var result = await ScanAsync();

        Assert.Equal(["logs/a.log"], result.ForgottenPaths);
        Assert.Equal(["gone.txt"], Deleted(result));
    }

    [Fact]
    public async Task With_keep_nothing_is_a_candidate_and_the_index_stays()
    {
        await BaselineAsync("a.txt", "b.txt");
        _files.Remove(At("a.txt"));
        _deleteMode = DeleteMode.Keep;

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Ok, result.State.LastProbe);
        Assert.Equal(BaselineState.Established, result.State.Baseline);
        Assert.Equal(["b.txt"], result.SeenPaths);
        Assert.Empty(result.DeletionCandidates);
        Assert.Empty(result.ForgottenPaths);
    }

    [Theory]
    [InlineData("no baseline")]
    [InlineData("index generation changed")]
    [InlineData("no state")]
    public async Task Without_a_usable_baseline_missing_entries_are_forgotten_not_deleted(string reason)
    {
        await BaselineAsync("a.txt", "b.txt");
        _files.Remove(At("a.txt"));
        switch (reason)
        {
            case "no baseline":
                _state = _state! with { Baseline = BaselineState.None, RootIdentity = null };
                break;
            case "index generation changed":
                _generation = 2;
                break;
            default:
                _state = null;
                break;
        }

        var result = await ScanAsync();

        Assert.Equal(BaselineState.Established, result.State.Baseline);
        Assert.Equal(_generation, result.State.IndexGeneration);
        Assert.Empty(result.DeletionCandidates);
        Assert.Equal(["a.txt"], result.ForgottenPaths);
    }

    [Fact]
    public async Task A_changed_client_path_forgets_the_index_and_starts_without_a_baseline()
    {
        await BaselineAsync("a.txt", "b.txt");
        _clientPath = "/mnt/disk/other";
        _files.AddDirectory(new LocalPath(_clientPath));
        _files.WriteFile(new LocalPath(_clientPath).Append("b.txt"), Encoding.UTF8.GetBytes("x"));

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Ok, result.State.LastProbe);
        Assert.Equal(_clientPath, result.State.ClientPath);
        Assert.Equal(["a.txt", "b.txt"], result.ForgottenPaths);
        Assert.Equal(["b.txt"], result.Candidates.Select(c => c.RelativePath));
        Assert.Empty(result.DeletionCandidates);
    }

    [Fact]
    public async Task A_changed_client_path_that_is_not_there_already_drops_the_old_baseline()
    {
        await BaselineAsync("a.txt");
        _clientPath = "/mnt/disk/other";

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.NotFound, result.State.LastProbe);
        Assert.Equal(BaselineState.None, result.State.Baseline);
        Assert.Null(result.State.RootIdentity);
        Assert.Equal(["a.txt"], result.ForgottenPaths);
        Assert.Empty(result.DeletionCandidates);
    }

    [Fact]
    public async Task An_unreadable_folder_stops_every_deletion_of_the_source()
    {
        var confirmed = Enumerable.Range(0, 20).Select(i => $"private/{i}.txt").Append("gone.txt").Append("a.txt").ToArray();
        await BaselineAsync(confirmed);
        var before = _state!;
        _files.Remove(At("gone.txt"));
        _files.DenyRead(At("private"));

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Ok, result.State.LastProbe);
        Assert.False(result.State.LastScanComplete);
        Assert.Equal(before.Baseline, result.State.Baseline);
        Assert.Equal(before.RootIdentity, result.State.RootIdentity);
        Assert.Contains(new ScanIssue(ClientIssueCodes.Unreadable, "private"), result.Issues);
        Assert.Empty(result.DeletionCandidates);
    }

    [Fact]
    public async Task An_incomplete_first_scan_establishes_no_baseline()
    {
        Write("a.txt");
        Write("private/b.txt");
        _files.DenyRead(At("private"));

        var result = await ScanAsync();

        Assert.Equal(SourceProbeState.Ok, result.State.LastProbe);
        Assert.Equal(BaselineState.None, result.State.Baseline);
        Assert.Equal(["a.txt"], result.Candidates.Select(c => c.RelativePath));
    }

    [Theory]
    [InlineData(IndexEntryState.Pending)]
    [InlineData(IndexEntryState.DeletionReported)]
    public async Task Only_confirmed_entries_are_candidates(IndexEntryState other)
    {
        await BaselineAsync("a.txt", "b.txt", "c.txt");
        _index[0] = _index[0] with { State = other };
        _files.Remove(At("a.txt"));
        _files.Remove(At("b.txt"));

        var result = await ScanAsync();

        Assert.Equal(["b.txt"], Deleted(result));
    }

    [Fact]
    public async Task Where_case_is_significant_a_case_only_rename_still_deletes_nothing()
    {
        await BaselineAsync("Photo.jpg", "a.txt");
        _files.Move(At("Photo.jpg"), At("photo.jpg"));

        var result = await ScanAsync();

        // The server takes both names for one Node: deleting the old one would delete the new one.
        Assert.Empty(Deleted(result));
        Assert.Equal(["Photo.jpg"], result.ForgottenPaths);
    }

    [Fact]
    public async Task Where_case_is_not_significant_a_case_only_rename_deletes_nothing()
    {
        var files = new InMemoryFileSystem(PathRules.Windows);
        var root = new LocalPath(@"C:\photos");
        files.AddDirectory(root);
        files.WriteFile(root.Append("photo.jpg"), Encoding.UTF8.GetBytes("x"));
        files.WriteFile(root.Append("a.txt"), Encoding.UTF8.GetBytes("x"));
        var scanner = new SafeSourceScanner(files, _environment, TimeProvider.System);
        var probe = await files.ProbeSourceRootAsync(root, TestContext.None);
        var state = new SourceState(
            Job, 0, "Docs", @"c:\photos", DeviceRoot, probe.Identity, BaselineState.Established, Then, true, null, false,
            SourceProbeState.Ok, 1);
        IndexEntry[] index = [Entry("Photo.jpg"), Entry("a.txt"), Entry("gone.txt")];

        var result = await scanner.ScanAsync(
            new SourceScanRequest(
                Job, 0, "Docs", @"C:\photos", DeviceRoot, DeleteMode.Propagate, null, _limits, 1, state, index),
            TestContext.None);

        Assert.Equal(["gone.txt"], Deleted(result));
        Assert.Equal(["Photo.jpg"], result.ForgottenPaths);
    }

    [Fact]
    public async Task The_cancellation_of_the_caller_is_not_a_probe_error()
    {
        using var cancel = new CancellationTokenSource();
        _faulty.OnProbe = (_, _) =>
        {
            cancel.Cancel();
            throw new OperationCanceledException(cancel.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ScanAsync(cancel.Token));
    }

    [Fact]
    public async Task A_timeout_looking_at_the_folders_above_the_root_does_not_stop_the_scan()
    {
        await BaselineAsync("a.txt", "b.txt");
        _files.Remove(At("a.txt"));
        var calls = 0;

        // The first probe is the one of the root; the second, the search for the folders of the agent.
        _faulty.OnProbe = (_, p) => ++calls == 2 ? throw new OperationCanceledException() : p;

        var result = await ScanAsync();

        Assert.Equal(["a.txt"], Deleted(result));
    }

    // ---- sources of the Job

    [Fact]
    public void Sources_removed_from_the_job_are_forgotten_and_renamed_ones_move()
    {
        SourceState[] stored =
        [
            Stored(0, "Docs", "/a"), Stored(1, "Old", "/b"), Stored(2, "Gone", "/c"), Stored(3, "Moved", "/d"),
        ];

        var changes = SourcePlanner.Plan(
            [new("Docs", "/a", null), new("New", "/b", null), new("Other", "/e", null)], stored, PathRules.Linux);

        Assert.Equal([("Old", "New")], changes.Renamed);
        Assert.Equal(["Gone", "Moved"], changes.Removed.Order(StringComparer.Ordinal));
    }

    private static class TestContext
    {
        public static readonly CancellationToken None = CancellationToken.None;
    }

    private static SourceState Stored(int position, string name, string path) =>
        new(Job, position, name, path, DeviceRoot, null, BaselineState.None, null, false, null, false, SourceProbeState.Ok, 1);

    private static IndexEntry Entry(string path) =>
        new(Job, "Docs", path, 1, Then, "hash", null, IndexEntryState.Confirmed, null, Guid.Empty, Then);

    private static LocalPath At(string relative) => new($"{Source}/{relative}");

    private static string[] Deleted(SourceScanResult result) =>
        [.. result.DeletionCandidates.Select(e => e.RelativePath).Order(StringComparer.Ordinal)];

    private void Write(string relative, string content = "x", DateTimeOffset? mtime = null)
    {
        _files.WriteFile(At(relative), Encoding.UTF8.GetBytes(content));
        _files.SetLastWriteTime(At(relative), mtime ?? Then);
    }

    /// <summary>Puts entries in the index as confirmed, whether or not the files are there.</summary>
    private void Confirm(params string[] paths) => _index.AddRange(paths.Select(Entry));

    /// <summary>Writes the files, confirms them and stores the state of a complete scan over them.</summary>
    private async Task BaselineAsync(params string[] paths)
    {
        foreach (var path in paths)
            Write(path);
        foreach (var path in paths)
        {
            var stat = await _files.StatAsync(At(path), CancellationToken.None);
            _index.Add(Entry(path) with { FileIdentity = stat!.FileId });
        }

        var probe = await _faulty.ProbeSourceRootAsync(new LocalPath(_clientPath), CancellationToken.None);
        _state = new SourceState(
            Job, 0, "Docs", _clientPath, DeviceRoot, probe.Identity, BaselineState.Established, Then, true, null, false,
            SourceProbeState.Ok, _generation);
    }

    private Task<SourceScanResult> ScanAsync(CancellationToken ct = default)
    {
        var scanner = new SafeSourceScanner(_faulty, _environment, TimeProvider.System);
        return scanner.ScanAsync(
            new SourceScanRequest(
                Job, 0, "Docs", _clientPath, DeviceRoot, _deleteMode, _filters, _limits, _generation, _state, _index),
            ct);
    }
}
