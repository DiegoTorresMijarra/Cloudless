using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

public sealed record SourceWatchOptions
{
    public TimeSpan FullScanMaxAge { get; init; } = TimeSpan.FromHours(24);

    /// <summary>More folders than this to list, and the whole source is scanned.</summary>
    public int MaxDirtyDirectories { get; init; } = 1000;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(1);

    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>What a partial scan may rely on: the folders to list and the root they belong to.</summary>
public sealed record PartialScan(ScanScope Scope, RootIdentity Root, string? Device);

/// <param name="Partial">Whether only a part of the tree was listed.</param>
/// <param name="Root">Null if the file system of the root cannot be relied on to notify changes.</param>
public sealed record ScanCoverage(bool Partial, bool Complete, RootIdentity? Root, string? Device);

/// <summary>One scan of one source, from before it starts until its plan is saved.</summary>
public sealed class WatchTicket
{
    public PartialScan? Partial { get; init; }

    internal (Guid Job, string Source) Key { get; init; }

    /// <summary>Changes numbered up to this one happened before the scan started.</summary>
    internal long Sequence { get; init; }

    internal IChangeSubscription? Subscription { get; init; }

    internal string Fingerprint { get; init; } = "";

    internal DateTimeOffset StartedAt { get; init; }
}

/// <summary>
/// The watchers of the sources and what each one has seen since the last full scan (agente-pc.md 4.11). All of it in
/// memory, and in doubt the scan is full. It never starts a run.
/// </summary>
public sealed class SourceWatches(IChangeWatcher watcher, TimeProvider time, SourceWatchOptions? options = null) : IDisposable
{
    private readonly SourceWatchOptions _options = options ?? new();
    private readonly Dictionary<(Guid Job, string Source), Watched> _sources = [];
    private readonly Lock _gate = new();
    private long _sequence;

    /// <summary>Watches the sources of these jobs and stops watching the others. It also empties the watchers.</summary>
    public void Sync(IReadOnlyList<AgentJob> jobs)
    {
        lock (_gate)
        {
            var wanted = new Dictionary<(Guid Job, string Source), string>();
            foreach (var job in jobs.Where(j => j.Enabled))
            {
                foreach (var source in job.Sources)
                    wanted[(job.Id, source.Name)] = source.ClientPath;
            }

            foreach (var (key, old) in _sources.ToArray())
            {
                if (!wanted.TryGetValue(key, out var path) || path != old.ClientPath)
                    Remove(key);
            }

            foreach (var (key, path) in wanted)
            {
                if (Of(key, path) is not { } source)
                    continue;
                Drain(source);
                Ensure(source);
            }
        }
    }

    /// <summary>Called before the scan: the watcher is alive from here on.</summary>
    public WatchTicket Begin(SourceScanRequest request, bool fullRequired)
    {
        lock (_gate)
        {
            var key = (request.JobId, request.SourceName);
            if (Of(key, request.ClientPath) is not { } source)
                return new WatchTicket { Key = key };

            Drain(source);
            Ensure(source);
            var now = time.GetUtcNow();
            var fingerprint = FingerprintOf(request);
            PartialScan? partial = null;
            if (!fullRequired
                && source.Subscription is not null
                && source.CoveredAt is { } covered
                && source.Root is { } root
                && source.Fingerprint == fingerprint
                && now >= covered
                && now - covered < _options.FullScanMaxAge
                && ScopeOf(source, request.Index) is { } scope)
            {
                partial = new PartialScan(scope, root, source.Device);
            }

            return new WatchTicket
            {
                Key = key,
                Sequence = _sequence,
                Subscription = source.Subscription,
                Fingerprint = fingerprint,
                StartedAt = now,
                Partial = partial,
            };
        }
    }

    /// <summary>Called once the plan made with the scan is saved. Without it, what was dirty stays dirty.</summary>
    public void Commit(WatchTicket ticket, SourceScanResult result)
    {
        lock (_gate)
        {
            if (!_sources.TryGetValue(ticket.Key, out var source))
                return;

            // What arrives now is numbered after the ticket, so it is not taken as attended.
            Drain(source);
            if (result.Coverage is not { } coverage)
            {
                Lose(source);
                return;
            }

            if (source.Root is not null && (coverage.Root != source.Root || coverage.Device != source.Device))
            {
                // Another tree is there now: the watcher may still be on the old one.
                Lose(source);
                return;
            }

            if (!coverage.Complete)
            {
                source.CoveredAt = null;
                return;
            }

            Forget(source.Dirty, ticket.Sequence);
            Forget(source.Subtrees, ticket.Sequence);
            source.Candidates = result.Candidates.ToDictionary(
                c => c.RelativePath, c => (c.Size, c.MTimeUtc), StringComparer.Ordinal);
            source.Deletions = [.. result.DeletionCandidates.Select(e => e.RelativePath)];
            source.Issues = [.. result.Issues.Where(i => i.RelativePath.Length > 0).Select(i => i.RelativePath)];

            // Only a full scan that the same watcher saw from beginning to end vouches for the rest of the tree.
            if (!coverage.Partial && coverage.Root is not null && ticket.Subscription is not null
                && ReferenceEquals(ticket.Subscription, source.Subscription) && source.LostAt <= ticket.Sequence)
            {
                source.CoveredAt = ticket.StartedAt;
                source.Root = coverage.Root;
                source.Device = coverage.Device;
                source.Fingerprint = ticket.Fingerprint;
                source.Failures = 0;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var key in _sources.Keys.ToArray())
                Remove(key);
        }
    }

    /// <summary>Null if the path cannot be a root: it is scanned in full, as always.</summary>
    private Watched? Of((Guid Job, string Source) key, string clientPath)
    {
        if (_sources.TryGetValue(key, out var known))
        {
            if (known.ClientPath == clientPath)
                return known;
            Remove(key);
        }

        // A network share is not watched: it does not say all that changes in it.
        if (clientPath.StartsWith(@"\\", StringComparison.Ordinal))
            return null;

        try
        {
            var source = new Watched(clientPath, new LocalPath(clientPath));
            _sources[key] = source;
            return source;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private void Remove((Guid Job, string Source) key)
    {
        if (_sources.Remove(key, out var source))
            source.Subscription?.Dispose();
    }

    private void Ensure(Watched source)
    {
        if (source.Subscription is not null || time.GetUtcNow() < source.NextAttempt)
            return;
        source.Subscription = watcher.Watch(source.Path);
        Drain(source);
    }

    /// <summary>The watcher is dropped and what it vouched for with it. It is made again, with a growing wait.</summary>
    private void Lose(Watched source)
    {
        source.LostAt = ++_sequence;
        var vouched = source.CoveredAt is not null;
        source.CoveredAt = null;
        source.Root = null;
        source.Device = null;
        source.Dirty.Clear();
        source.Subtrees.Clear();
        if (source.Subscription is null)
            return;

        source.Subscription.Dispose();
        source.Subscription = null;

        // One that had worked is made again at once; one that keeps failing waits.
        source.Failures = vouched ? 0 : source.Failures + 1;
        var wait = source.Failures == 0
            ? TimeSpan.Zero
            : _options.RetryDelay * Math.Pow(2, Math.Min(source.Failures - 1, 20));
        source.NextAttempt = time.GetUtcNow() + (wait < _options.MaxRetryDelay ? wait : _options.MaxRetryDelay);
    }

    private void Drain(Watched source)
    {
        if (source.Subscription is null)
            return;

        var batch = source.Subscription.Drain();
        if (batch.Overflowed)
        {
            Lose(source);
            return;
        }

        Add(source.Dirty, source.Path, batch.DirtyDirectories);
        Add(source.Subtrees, source.Path, batch.NewDirectories ?? []);
        if (source.Dirty.Count + source.Subtrees.Count > _options.MaxDirtyDirectories)
        {
            // Too much to remember: forgotten, and the whole tree is scanned.
            source.LostAt = ++_sequence;
            source.CoveredAt = null;
            source.Dirty.Clear();
            source.Subtrees.Clear();
        }
    }

    private void Add(Dictionary<string, long> into, LocalPath root, IReadOnlyCollection<LocalPath> folders)
    {
        foreach (var folder in folders)
        {
            if (RelativeTo(root, folder) is { } relative)
                into[relative] = ++_sequence;
        }
    }

    private static string? RelativeTo(LocalPath root, LocalPath path)
    {
        var names = new Stack<string>();
        for (var current = path; current is not null; current = current.Parent)
        {
            if (current == root)
                return string.Join('/', names);
            names.Push(current.Name);
        }

        return null;
    }

    private static void Forget(Dictionary<string, long> folders, long upTo)
    {
        foreach (var (folder, sequence) in folders.ToArray())
        {
            if (sequence <= upTo)
                folders.Remove(folder);
        }
    }

    /// <summary>
    /// What changed, and what the index still owes: entries not confirmed, and files and deletions of earlier plans that
    /// have not reached it (a run may be given up after its plan). Null if it is too much for a partial scan.
    /// </summary>
    private ScanScope? ScopeOf(Watched source, IReadOnlyList<IndexEntry> index)
    {
        var directories = new HashSet<string>(source.Dirty.Keys, StringComparer.Ordinal);
        var known = index.ToDictionary(e => e.RelativePath, StringComparer.Ordinal);
        foreach (var entry in index)
        {
            if (entry.State is not (IndexEntryState.Confirmed or IndexEntryState.DeletionReported))
                directories.Add(FolderOf(entry.RelativePath));
        }

        foreach (var (path, (size, mtime)) in source.Candidates)
        {
            if (!known.TryGetValue(path, out var entry) || entry.State != IndexEntryState.Confirmed || entry.Size != size
                || entry.MTimeUtc.UtcTicks / TimeSpan.TicksPerMillisecond != mtime.UtcTicks / TimeSpan.TicksPerMillisecond)
            {
                directories.Add(FolderOf(path));
            }
        }

        foreach (var path in source.Deletions)
        {
            if (known.TryGetValue(path, out var entry) && entry.State == IndexEntryState.Confirmed)
                directories.Add(FolderOf(path));
        }

        foreach (var path in source.Issues)
            directories.Add(FolderOf(path));

        return directories.Count + source.Subtrees.Count > _options.MaxDirtyDirectories
            ? null
            : new ScanScope(directories, [.. source.Subtrees.Keys]);
    }

    private static string FolderOf(string path) => path[..Math.Max(path.LastIndexOf('/'), 0)];

    private static string FingerprintOf(SourceScanRequest request)
    {
        var filters = request.Filters;
        return string.Join(
            '\u001f',
            request.ClientPath,
            request.DeviceRootNodeId,
            request.DeleteMode,
            request.IndexGeneration,
            request.Limits,
            filters is null ? "" : string.Join('\u001e', filters.Include),
            filters is null ? "" : string.Join('\u001e', filters.Exclude),
            filters?.MaxFileSizeBytes,
            filters?.ExcludeHidden);
    }

    private sealed class Watched(string clientPath, LocalPath path)
    {
        public string ClientPath => clientPath;

        public LocalPath Path => path;

        public IChangeSubscription? Subscription { get; set; }

        /// <summary>Folders with changes, each with the number of the last one.</summary>
        public Dictionary<string, long> Dirty { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, long> Subtrees { get; } = new(StringComparer.Ordinal);

        /// <summary>When the full scan that vouches for the rest of the tree started; null if none does.</summary>
        public DateTimeOffset? CoveredAt { get; set; }

        public RootIdentity? Root { get; set; }

        public string? Device { get; set; }

        public string? Fingerprint { get; set; }

        public long LostAt { get; set; }

        public int Failures { get; set; }

        public DateTimeOffset NextAttempt { get; set; }

        public Dictionary<string, (long Size, DateTimeOffset MTimeUtc)> Candidates { get; set; } = [];

        public List<string> Deletions { get; set; } = [];

        public List<string> Issues { get; set; } = [];
    }
}
