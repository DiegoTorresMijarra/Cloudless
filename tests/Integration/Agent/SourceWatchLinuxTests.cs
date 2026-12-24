using System.Runtime.Versioning;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0202 with the real watcher and file system (inotify).</summary>
[SupportedOSPlatform("linux")]
public sealed class SourceWatchLinuxTests : IDisposable
{
    private static readonly Guid Job = Guid.NewGuid();
    private static readonly Guid DeviceRoot = Guid.NewGuid();

    private readonly string _work = Directory.CreateTempSubdirectory("dc-watch-").FullName;
    private readonly RecordingWatcher _watcher = new(new LinuxChangeWatcher());
    private readonly Dictionary<string, IndexEntry> _index = new(StringComparer.Ordinal);
    private readonly SafeSourceScanner _scanner;
    private SourceWatches _watches;
    private SourceState? _state;
    private string _source;

    public SourceWatchLinuxTests()
    {
        _source = Path.Combine(_work, "source");
        Directory.CreateDirectory(_source);
        _watches = new SourceWatches(_watcher, TimeProvider.System);

        // Containers and CI runners have no udev links: without a volume id there is no baseline, and no partial scan.
        var byUuid = Directory.CreateDirectory(Path.Combine(_work, "by-uuid")).FullName;
        var device = Shell.Run("findmnt", "-n", "-o", "SOURCE", "-T", _work).Output;
        File.CreateSymbolicLink(Path.Combine(byUuid, Guid.NewGuid().ToString()), device);
        _scanner = new(
            new LinuxFileSystem(new LinuxFileSystemOptions { ByUuidPath = byUuid }),
            new FakeProcessEnvironment(), TimeProvider.System);
    }

    public void Dispose()
    {
        _watches.Dispose();
        Directory.Delete(_work, true);
    }

    [Fact]
    public async Task After_random_operations_on_disk_a_partial_scan_equals_a_full_one()
    {
        var partials = 0;
        for (var seed = 0; seed < 40; seed++)
        {
            _watches.Dispose();
            _watches = new SourceWatches(_watcher, TimeProvider.System);
            _index.Clear();
            _state = null;
            _source = Path.Combine(_work, $"source{seed}");
            Directory.CreateDirectory(_source);
            var random = new Random(seed);
            var folders = new List<string> { "", "a", "a/b", "d" };
            var files = new List<string> { "r", "a/x", "a/b/y", "d/w" };
            foreach (var path in files)
                Write(path);
            Assert.False((await RunAsync()).Coverage?.Partial ?? false);

            var trace = Mutate(random, folders, files);
            await _watcher.SettleAsync(_source);
            var full = await _scanner.ScanAsync(Request(), CancellationToken.None);
            var result = await RunAsync();

            partials += result.Coverage?.Partial == true ? 1 : 0;
            var message = $"seed {seed}: {trace}";
            Assert.True(Candidates(full).SequenceEqual(Candidates(result)), message);
            Assert.True(Deleted(full).SequenceEqual(Deleted(result)), message);
        }

        Assert.True(partials > 30, $"{partials} partial scans");
    }

    [Fact]
    public async Task A_root_deleted_and_made_again_is_scanned_in_full()
    {
        Write("a/x");
        await RunAsync();
        Assert.True((await RunAsync()).Coverage?.Partial);

        Directory.Delete(_source, true);
        Write("b/y");
        await _watcher.UntilLostAsync();
        var result = await RunAsync();

        Assert.False(result.Coverage?.Partial);
        Assert.Equal(["b/y"], Candidates(result));
    }

    private string Mutate(Random random, List<string> folders, List<string> files)
    {
        var trace = new StringBuilder();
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
                    Write(written, $"changed {next++}");
                    trace.Append($"write {written}; ");
                    break;
                case 2 when files.Count > 0:
                    var gone = files[random.Next(files.Count)];
                    File.Delete(At(gone));
                    files.Remove(gone);
                    trace.Append($"delete {gone}; ");
                    break;
                case 3:
                    // Written at once: the files land before the new folders are watched.
                    var made = Join($"m{next++}");
                    var nested = $"{made}/one/two/f";
                    Write(nested);
                    folders.AddRange([made, $"{made}/one", $"{made}/one/two"]);
                    files.Add(nested);
                    trace.Append($"mkdir {nested}; ");
                    break;
                case 4 when folder.Length > 0:
                    var target = folders[random.Next(folders.Count)];
                    if (target == folder || target.StartsWith(folder + "/", StringComparison.Ordinal))
                        break;
                    var moved = (target.Length == 0 ? "" : target + "/") + $"mv{next++}";
                    Directory.Move(At(folder), At(moved));
                    string Renamed(string p) => p == folder || p.StartsWith(folder + "/", StringComparison.Ordinal) ? moved + p[folder.Length..] : p;
                    Replace(folders, Renamed);
                    Replace(files, Renamed);
                    trace.Append($"move {folder} {moved}; ");
                    break;
            }
        }

        return trace.ToString();
    }

    private static void Replace(List<string> list, Func<string, string> map)
    {
        for (var i = 0; i < list.Count; i++)
            list[i] = map(list[i]);
    }

    private SourceScanRequest Request() => new(
        Job, 0, "source", _source, DeviceRoot, DeleteMode.Propagate, null, new ScanLimits(100_000), 1, _state,
        [.. _index.Values]);

    private async Task<SourceScanResult> RunAsync()
    {
        var request = Request();
        var ticket = _watches.Begin(request, false);
        var result = await _scanner.ScanAsync(request with { Partial = ticket.Partial }, CancellationToken.None);
        foreach (var path in result.ForgottenPaths)
            _index.Remove(path);
        _state = result.State;
        _watches.Commit(ticket, result);
        foreach (var candidate in result.Candidates)
        {
            _index[candidate.RelativePath] = new IndexEntry(
                Job, "source", candidate.RelativePath, candidate.Size, candidate.MTimeUtc, candidate.Sha256,
                candidate.FileIdentity, IndexEntryState.Confirmed, null, Guid.Empty, DateTimeOffset.UtcNow);
        }

        foreach (var deleted in result.DeletionCandidates)
            _index.Remove(deleted.RelativePath);
        return result;
    }

    private static string[] Candidates(SourceScanResult result) =>
        [.. result.Candidates.Select(c => c.RelativePath).Order(StringComparer.Ordinal)];

    private static string[] Deleted(SourceScanResult result) =>
        [.. result.DeletionCandidates.Select(e => e.RelativePath).Order(StringComparer.Ordinal)];

    private string At(string relative) => Path.Combine(_source, relative);

    private void Write(string relative, string content = "content")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
        File.WriteAllText(At(relative), content);
    }

    /// <summary>The real watcher, with a second view of it to know when the events have arrived.</summary>
    private sealed class RecordingWatcher(IChangeWatcher inner) : IChangeWatcher
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        private readonly List<Subscription> _live = [];

        public IChangeSubscription Watch(LocalPath root)
        {
            var subscription = new Subscription(inner.Watch(root));
            _live.Add(subscription);
            return subscription;
        }

        /// <summary>Writes a marker last: inotify delivers in order, so everything before it has arrived too.</summary>
        public async Task SettleAsync(string root)
        {
            var folder = Path.Combine(root, "r-marker");
            Directory.CreateDirectory(folder);
            var marker = new LocalPath(folder);
            var subscription = _live[^1];
            var deadline = DateTime.UtcNow + Timeout;
            while (!subscription.Heard(batch => batch.NewDirectories?.Contains(marker) == true || batch.Overflowed))
            {
                Assert.True(DateTime.UtcNow < deadline, "The watcher never reported the marker.");
                await Task.Delay(10);
            }
        }

        public async Task UntilLostAsync()
        {
            var subscription = _live[^1];
            var deadline = DateTime.UtcNow + Timeout;
            while (!subscription.Heard(batch => batch.Overflowed))
            {
                Assert.True(DateTime.UtcNow < deadline, "The watcher never said it lost the root.");
                await Task.Delay(10);
            }
        }

        private sealed class Subscription(IChangeSubscription inner) : IChangeSubscription
        {
            private readonly HashSet<LocalPath> _dirty = [];
            private readonly HashSet<LocalPath> _new = [];
            private bool _lost;

            public bool Heard(Func<ChangeBatch, bool> expected)
            {
                Pull();
                return expected(new ChangeBatch(_dirty, _lost, _new));
            }

            public ChangeBatch Drain()
            {
                Pull();
                var batch = new ChangeBatch([.. _dirty], _lost, [.. _new]);
                _dirty.Clear();
                _new.Clear();
                _lost = false;
                return batch;
            }

            public void Dispose() => inner.Dispose();

            private void Pull()
            {
                var batch = inner.Drain();
                _dirty.UnionWith(batch.DirtyDirectories);
                _new.UnionWith(batch.NewDirectories ?? []);
                _lost |= batch.Overflowed;
            }
        }
    }
}
