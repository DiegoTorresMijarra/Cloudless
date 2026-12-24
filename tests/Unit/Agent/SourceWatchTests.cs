using System.Text;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>When a scan may list only what the watcher saw change (agente-pc.md 4.11).</summary>
public sealed class SourceWatchTests : IDisposable
{
    private const string Source = "/mnt/disk/photos";
    private static readonly Guid Job = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DeviceRoot = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly VolumeInfo Disk = new("ext4", "uuid-a", false, true);

    private readonly InMemoryFileSystem _files = new();
    private readonly InMemoryChangeWatcher _inner;
    private readonly CountingWatcher _watcher;
    private readonly ManualTime _time = new();
    private readonly Dictionary<string, IndexEntry> _index = new(StringComparer.Ordinal);
    private readonly List<string> _listed = [];
    private readonly SafeSourceScanner _scanner;
    private SourceWatches _watches;
    private SourceState? _state;
    private AgentFilters? _filters;
    private string _clientPath = Source;
    private Guid _deviceRoot = DeviceRoot;
    private int _generation = 1;

    public SourceWatchTests()
    {
        _inner = new InMemoryChangeWatcher(_files);
        _watcher = new CountingWatcher(_inner);
        _files.AddDirectory(new LocalPath("/mnt/disk"));
        _files.Mount(new LocalPath("/mnt/disk"), Disk);
        _files.AddDirectory(new LocalPath(Source));
        _files.Enumerating = path =>
        {
            if (path.Value == Source || path.Value.StartsWith(Source + "/", StringComparison.Ordinal))
                _listed.Add(path.Value[Source.Length..].TrimStart('/'));
        };
        _scanner = new SafeSourceScanner(_files, new FakeProcessEnvironment(), _time);
        _watches = new SourceWatches(_watcher, _time);
    }

    public void Dispose() => _watches.Dispose();

    // ---- issue 0202

    [Fact]
    public async Task A_partial_scan_lists_only_the_dirty_folder()
    {
        for (var folder = 0; folder < 100; folder++)
        {
            for (var file = 0; file < 100; file++)
                Write($"d{folder}/f{file}");
        }

        Write("a/b/x.txt");
        await SettleAsync();
        _time.Advance(TimeSpan.FromHours(1));

        Write("a/b/x.txt", "changed");
        _listed.Clear();
        var result = await RunAsync();

        Assert.True(result.Coverage?.Partial);
        // The folders above are read only to reach it.
        Assert.Equal(["", "a", "a/b"], _listed.Order(StringComparer.Ordinal));
        Assert.Equal(["a/b/x.txt"], Candidates(result));
        Assert.Empty(result.DeletionCandidates);
    }

    [Fact]
    public async Task An_overflow_makes_the_scan_full()
    {
        Write("a/x");
        Write("b/y");
        await SettleAsync();

        _inner.Overflow();
        var result = await RunAsync();

        Assert.False(result.Coverage?.Partial);
        Assert.True((await RunAsync()).Coverage?.Partial);
    }

    [Fact]
    public async Task A_full_scan_older_than_a_day_is_done_again()
    {
        Write("a/x");
        await SettleAsync();

        _time.Advance(TimeSpan.FromHours(23));
        Assert.True((await RunAsync()).Coverage?.Partial);
        _time.Advance(TimeSpan.FromHours(2));
        Assert.False((await RunAsync()).Coverage?.Partial);
    }

    [Fact]
    public async Task A_deletion_whose_event_was_lost_waits_for_the_next_full_scan()
    {
        Write("a/x");
        Write("b/y");
        await SettleAsync();
        _watcher.Deaf = true;
        _files.Remove(At("a/x"));

        Write("b/z");
        _watcher.Deaf = false;
        Write("b/w");
        var partial = await RunAsync();
        _time.Advance(TimeSpan.FromHours(25));
        var full = await RunAsync();

        Assert.True(partial.Coverage?.Partial);
        Assert.Empty(partial.DeletionCandidates);
        Assert.Equal(["a/x"], Deleted(full));
    }

    [Fact]
    public async Task A_watcher_that_cannot_see_everything_makes_every_scan_full()
    {
        Write("a/x");
        _watcher.Broken = true;

        await SettleAsync();

        Assert.False((await RunAsync()).Coverage?.Partial);
        Assert.False((await RunAsync()).Coverage?.Partial);
    }

    [Fact]
    public async Task An_unreadable_folder_keeps_the_scans_full()
    {
        Write("a/x");
        Write("secret/y");
        _files.DenyRead(At("secret"));

        await SettleAsync();

        Assert.False((await RunAsync()).Coverage?.Partial);
    }

    // ---- what may not be assumed

    [Fact]
    public async Task A_restart_scans_in_full()
    {
        Write("a/x");
        await SettleAsync();

        _watches.Dispose();
        _watches = new SourceWatches(_watcher, _time);

        Assert.False((await RunAsync()).Coverage?.Partial);
    }

    [Theory]
    [InlineData("filters")]
    [InlineData("generation")]
    [InlineData("deviceRoot")]
    [InlineData("reconciliation")]
    [InlineData("rootReplaced")]
    [InlineData("volume")]
    [InlineData("network")]
    [InlineData("clock")]
    public async Task A_change_of_what_the_scan_stands_on_makes_it_full(string what)
    {
        Write("a/x");
        await SettleAsync();

        var fullRequired = false;
        switch (what)
        {
            case "filters": _filters = new AgentFilters([], ["*.tmp"], null, false); break;
            case "generation": _generation = 2; break;
            case "deviceRoot": _deviceRoot = Guid.NewGuid(); break;
            case "reconciliation": fullRequired = true; break;
            case "rootReplaced":
                _files.Move(At(""), new LocalPath("/mnt/disk/old"));
                Write("a/x");
                break;
            case "volume": _files.Mount(new LocalPath("/mnt/disk"), Disk with { VolumeId = "uuid-b" }); break;
            case "network": _files.Mount(new LocalPath("/mnt/disk"), Disk with { IsNetwork = true }); break;
            case "clock": _time.Advance(TimeSpan.FromHours(-1)); break;
        }

        var result = await RunAsync(fullRequired: fullRequired);

        Assert.False(result.Coverage?.Partial);
    }

    [Fact]
    public async Task A_deleted_folder_is_reported_with_all_it_held_and_nothing_else()
    {
        Write("a/b/x");
        Write("a/b/c/y");
        Write("a/keep");
        Write("z/other");
        await SettleAsync();

        _files.Remove(At("a/b"));
        var result = await RunAsync();

        Assert.True(result.Coverage?.Partial);
        Assert.Equal(["a/b/c/y", "a/b/x"], Deleted(result));
    }

    [Fact]
    public async Task A_moved_folder_is_listed_with_all_below_where_it_lands()
    {
        Write("a/m/deep/x");
        Write("b/y");
        await SettleAsync();

        _files.Move(At("a/m"), At("b/m"));
        var result = await RunAsync();

        Assert.True(result.Coverage?.Partial);
        Assert.Equal(["b/m/deep/x"], Candidates(result));
        Assert.Equal(["a/m/deep/x"], Deleted(result));
    }

    [Fact]
    public async Task A_new_folder_is_listed_with_all_below()
    {
        Write("a/x");
        await SettleAsync();
        _files.AddDirectory(At("n"));
        _watcher.Deaf = true;
        Write("n/one/two/y");
        _watcher.Deaf = false;

        var result = await RunAsync();

        Assert.True(result.Coverage?.Partial);
        Assert.Equal(["n/one/two/y"], Candidates(result));
    }

    [Fact]
    public async Task An_entry_not_confirmed_is_still_a_candidate_from_a_clean_folder()
    {
        Write("a/x");
        Write("b/y");
        await SettleAsync();
        _index["a/x"] = _index["a/x"] with { State = IndexEntryState.Pending };

        var result = await RunAsync();

        Assert.True(result.Coverage?.Partial);
        Assert.Equal(["a/x"], Candidates(result));
    }

    [Fact]
    public async Task A_file_that_never_reached_the_index_is_still_a_candidate()
    {
        Write("a/x");
        Write("b/y");
        await SettleAsync();
        Write("a/new");

        await RunAsync(confirm: false);
        var again = await RunAsync(confirm: false);

        Assert.True(again.Coverage?.Partial);
        Assert.Equal(["a/new"], Candidates(again));
    }

    [Fact]
    public async Task A_run_cut_before_its_plan_is_saved_keeps_the_folders_dirty()
    {
        Write("a/x");
        await SettleAsync();
        Write("a/y");

        await RunAsync(commit: false, confirm: false);
        var again = await RunAsync();

        Assert.True(again.Coverage?.Partial);
        Assert.Equal(["a/y"], Candidates(again));
    }

    [Fact]
    public async Task A_change_during_the_covering_scan_is_in_the_next_one()
    {
        Write("a/x");
        Write("b/y");
        var listed = _files.Enumerating;
        _files.Enumerating = path =>
        {
            listed!(path);
            // "a" was already read when "b" is.
            if (path == At("b"))
            {
                _files.Enumerating = listed;
                Write("a/late");
            }
        };

        var first = await RunAsync();
        var second = await RunAsync();

        Assert.Equal(["a/x", "b/y"], Candidates(first));
        Assert.True(second.Coverage?.Partial);
        Assert.Equal(["a/late"], Candidates(second));
    }

    [Fact]
    public async Task Too_many_dirty_folders_make_the_scan_full()
    {
        _watches = new SourceWatches(_watcher, _time, new SourceWatchOptions { MaxDirtyDirectories = 3 });
        for (var i = 0; i < 5; i++)
            Write($"d{i}/x");
        await SettleAsync();

        for (var i = 0; i < 5; i++)
            Write($"d{i}/y");

        Assert.False((await RunAsync()).Coverage?.Partial);
    }

    [Fact]
    public async Task A_broken_watcher_is_made_again_only_after_a_wait()
    {
        Write("a/x");
        _watcher.Broken = true;
        await SettleAsync();
        var made = _watcher.Made;

        for (var i = 0; i < 20; i++)
            await RunAsync();
        Assert.Equal(made, _watcher.Made);

        _watcher.Broken = false;
        _time.Advance(TimeSpan.FromHours(2));
        await RunAsync();
        Assert.Equal(made + 1, _watcher.Made);
        Assert.True((await RunAsync()).Coverage?.Partial);
    }

    [Fact]
    public void Sync_watches_the_folders_of_the_enabled_jobs_and_stops_the_others()
    {
        AgentJob[] jobs = [AgentJobOf(enabled: true)];

        _watches.Sync(jobs);
        _watches.Sync(jobs);
        Assert.Equal((1, 1), (_watcher.Made, _watcher.Alive));

        _watches.Sync([AgentJobOf(enabled: false)]);
        Assert.Equal(0, _watcher.Alive);
    }

    /// <summary>A partial scan finds what a full one would, whatever was done to the tree.</summary>
    [Fact]
    public async Task After_random_operations_a_partial_scan_equals_a_full_one()
    {
        var partials = 0;
        for (var seed = 0; seed < 300; seed++)
        {
            _watches.Dispose();
            _watches = new SourceWatches(_watcher, _time);
            _index.Clear();
            _state = null;
            if (seed > 0)
                _files.Remove(At(""));
            _files.AddDirectory(At(""));
            var random = new Random(seed);
            foreach (var path in new[] { "r", "a/x", "a/b/y", "a/b/c/z", "d/w" })
                Write(path);
            await SettleAsync();

            var trace = Mutate(random);
            var full = await ScanAsync(null);
            var result = await RunAsync(commit: false, confirm: false);

            partials += result.Coverage?.Partial == true ? 1 : 0;
            var message = $"seed {seed}: {trace}";
            Assert.True(Candidates(full).SequenceEqual(Candidates(result)), message);
            Assert.True(Deleted(full).SequenceEqual(Deleted(result)), message);
        }

        Assert.True(partials > 200, $"{partials} partial scans");
    }

    private string Mutate(Random random)
    {
        var trace = new StringBuilder();
        var folders = new List<string> { "", "a", "a/b", "a/b/c", "d" };
        var files = new List<string> { "r", "a/x", "a/b/y", "a/b/c/z", "d/w" };
        var next = 0;
        for (var i = random.Next(1, 8); i > 0; i--)
        {
            var folder = folders[random.Next(folders.Count)];
            string Join(string name) => folder.Length == 0 ? name : $"{folder}/{name}";
            switch (random.Next(5))
            {
                case 0:
                    var created = Join($"n{next++}");
                    Write(created);
                    files.Add(created);
                    trace.Append($"create {created}; ");
                    break;
                case 1 when files.Count > 0:
                    var written = files[random.Next(files.Count)];
                    Write(written, $"v{next++}");
                    trace.Append($"write {written}; ");
                    break;
                case 2 when files.Count > 0:
                    var gone = files[random.Next(files.Count)];
                    _files.Remove(At(gone));
                    files.Remove(gone);
                    trace.Append($"delete {gone}; ");
                    break;
                case 3:
                    var made = Join($"m{next++}");
                    _files.AddDirectory(At(made));
                    folders.Add(made);
                    trace.Append($"mkdir {made}; ");
                    break;
                case 4 when folder.Length > 0:
                    var target = folders[random.Next(folders.Count)];
                    if (target == folder || target.StartsWith(folder + "/", StringComparison.Ordinal))
                        break;
                    var moved = (target.Length == 0 ? "" : target + "/") + $"mv{next++}";
                    _files.Move(At(folder), At(moved));
                    string Renamed(string p) => p == folder || p.StartsWith(folder + "/", StringComparison.Ordinal) ? moved + p[folder.Length..] : p;
                    folders = [.. folders.Select(Renamed)];
                    files = [.. files.Select(Renamed)];
                    trace.Append($"move {folder} {moved}; ");
                    break;
            }
        }

        return trace.ToString();
    }

    /// <summary>The covering full scan.</summary>
    private async Task SettleAsync()
    {
        var result = await RunAsync();
        Assert.False(result.Coverage?.Partial ?? false);
    }

    private SourceScanRequest Request() => new(
        Job, 0, "photos", _clientPath, _deviceRoot, DeleteMode.Propagate, _filters, new ScanLimits(1_000_000),
        _generation, _state, [.. _index.Values]);

    private Task<SourceScanResult> ScanAsync(PartialScan? partial) =>
        _scanner.ScanAsync(Request() with { Partial = partial }, CancellationToken.None);

    /// <summary>What a run does with a source: ticket, scan, keep the plan, and have the server take it.</summary>
    private async Task<SourceScanResult> RunAsync(bool commit = true, bool confirm = true, bool fullRequired = false)
    {
        var request = Request();
        var ticket = _watches.Begin(request, fullRequired);
        var result = await _scanner.ScanAsync(request with { Partial = ticket.Partial }, CancellationToken.None);
        foreach (var path in result.ForgottenPaths)
            _index.Remove(path);
        _state = result.State;
        if (commit)
            _watches.Commit(ticket, result);
        if (!confirm)
            return result;

        foreach (var candidate in result.Candidates)
        {
            _index[candidate.RelativePath] = new IndexEntry(
                Job, "photos", candidate.RelativePath, candidate.Size, candidate.MTimeUtc, candidate.Sha256,
                candidate.FileIdentity, IndexEntryState.Confirmed, null, Guid.Empty, _time.GetUtcNow());
        }

        foreach (var deleted in result.DeletionCandidates)
            _index.Remove(deleted.RelativePath);
        return result;
    }

    private AgentJob AgentJobOf(bool enabled) => new(
        Job, "job", 1, enabled, DeviceRoot, DeleteMode.Propagate, null!,
        [new AgentJobSource("photos", Source, null)], null, false);

    private static string[] Candidates(SourceScanResult result) =>
        [.. result.Candidates.Select(c => c.RelativePath).Order(StringComparer.Ordinal)];

    private static string[] Deleted(SourceScanResult result) =>
        [.. result.DeletionCandidates.Select(e => e.RelativePath).Order(StringComparer.Ordinal)];

    private LocalPath At(string relative) =>
        new(relative.Length == 0 ? _clientPath : $"{_clientPath}/{relative}");

    private void Write(string relative, string content = "content")
    {
        var parts = relative.Split('/');
        for (var i = 1; i < parts.Length; i++)
            _files.AddDirectory(At(string.Join('/', parts[..i])));
        _files.WriteFile(At(relative), Encoding.UTF8.GetBytes(content));
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class CountingWatcher(IChangeWatcher inner) : IChangeWatcher
    {
        private readonly List<Subscription> _subscriptions = [];
        private bool _deaf;

        public int Made { get; private set; }

        public int Alive { get; private set; }

        /// <summary>Changes are lost without a word.</summary>
        public bool Deaf
        {
            get => _deaf;
            set
            {
                // Whatever arrived before keeps; whatever arrived while deaf is dropped.
                foreach (var subscription in _subscriptions)
                    subscription.Switch(value);
                _deaf = value;
            }
        }

        /// <summary>Every subscription says it lost changes, as when inotify has no watches left.</summary>
        public bool Broken { get; set; }

        public IChangeSubscription Watch(LocalPath root)
        {
            Made++;
            Alive++;
            var subscription = new Subscription(this, inner.Watch(root));
            _subscriptions.Add(subscription);
            return subscription;
        }

        private sealed class Subscription(CountingWatcher owner, IChangeSubscription inner) : IChangeSubscription
        {
            private bool _disposed;

            private readonly HashSet<LocalPath> _dirty = [];
            private readonly HashSet<LocalPath> _new = [];
            private bool _lost;

            public void Switch(bool deaf)
            {
                var batch = inner.Drain();
                if (!deaf)
                    return;
                _dirty.UnionWith(batch.DirtyDirectories);
                _new.UnionWith(batch.NewDirectories ?? []);
                _lost |= batch.Overflowed;
            }

            public ChangeBatch Drain()
            {
                var heard = inner.Drain();
                var batch = new ChangeBatch(
                    [.. _dirty.Union(heard.DirtyDirectories)], _lost || heard.Overflowed, [.. _new.Union(heard.NewDirectories ?? [])]);
                _dirty.Clear();
                _new.Clear();
                _lost = false;
                return owner.Broken ? batch with { Overflowed = true } : batch;
            }

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                owner.Alive--;
                inner.Dispose();
            }
        }
    }
}
