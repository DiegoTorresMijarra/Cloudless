using DeviceCloud.Agent.Pc.Core.Backup.Filters;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>
/// Walks a source, applies the filters and hashes what is new or changed (agente-pc.md 4.2 to 4.6). It reads the index it
/// is given and writes nothing: what to do with the result is up to the caller. Whether the root is the one expected is
/// not looked at here (agente-pc.md 4.7).
/// </summary>
public sealed class ScanEngine(IFileSystem files, IProcessEnvironment environment, ScanOptions? options = null)
{
    private readonly ScanOptions _options = options ?? new ScanOptions();

    public async Task<ScanResult> ScanAsync(ScanRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folders = await AgentFolders.LocateAsync(files, environment.Paths, ct);
        var scan = new Scan(request, new JobFilterMatcher(request.Filters, files.Rules), files.Rules, folders);
        await WalkAsync(scan, ct);
        await HashAsync(scan, ct);
        return scan.Result();
    }

    private async Task WalkAsync(Scan scan, CancellationToken ct)
    {
        var root = scan.Request.Root;
        SourceRootProbe probe;
        try
        {
            probe = scan.Request.Probe ?? await files.ProbeSourceRootAsync(root, ct);
        }
        catch (Exception e) when (IsElementFailure(e, ct))
        {
            scan.Unreadable("");
            return;
        }

        // A root that is missing or is not what it was is reported by its probe, not by the walk.
        if (!probe.Exists || probe.Type is not (FsEntryType.File or FsEntryType.Directory))
        {
            scan.Incomplete.Add("");
            return;
        }

        scan.VolumeId = probe.Volume?.VolumeId;
        scan.StableIdentity = probe.Volume?.FileIdentityStable ?? false;
        if (await scan.Folders.ContainsRootAsync(files, root, ct))
        {
            scan.ForgetAll();
            return;
        }

        if (probe.Type == FsEntryType.File)
        {
            try
            {
                if (await files.StatAsync(root, ct) is { } file)
                {
                    scan.EntriesFound++;
                    scan.File(file, file.Name);
                }
            }
            catch (Exception e) when (IsElementFailure(e, ct))
            {
                scan.Unreadable("");
            }

            return;
        }

        // Deep: the folder is examined with all that hangs from it. A full scan is deep from the root.
        var pending = new Queue<(LocalPath Path, string Relative, bool Deep)>();
        pending.Enqueue((root, "", scan.IsSubtree("")));
        while (pending.TryDequeue(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            var entries = await ListAsync(scan, folder.Path, folder.Relative, ct);
            var examined = scan.Listing(folder.Relative, folder.Deep);
            foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                var relative = ProtocolPath.Join(folder.Relative, entry.Name);
                if (scan.IsOfTheAgent(entry))
                {
                    scan.ForgetUnder(relative);
                    continue;
                }

                scan.EntriesFound++;
                if (entry.Type == FsEntryType.Directory)
                    scan.Found(relative);

                // A folder that is only on the way to a dirty one has nothing else of it looked at.
                var onRoute = scan.IsOnRoute(relative);
                if (!examined && !onRoute)
                    continue;

                switch (entry.Type)
                {
                    case FsEntryType.File when examined:
                        scan.File(entry, relative);
                        break;
                    case FsEntryType.Directory when scan.Directory(entry, relative):
                        // A folder of which nothing is known is examined whole.
                        var deep = folder.Deep || scan.IsSubtree(relative) || (examined && !scan.IsIndexed(relative));
                        if (deep || onRoute)
                            pending.Enqueue((entry.Path, relative, deep));
                        break;
                    case FsEntryType.Link:
                        scan.Link(entry, relative);
                        break;
                }
            }
        }
    }

    private async Task<List<FsEntry>> ListAsync(Scan scan, LocalPath folder, string relative, CancellationToken ct)
    {
        var entries = new List<FsEntry>();
        try
        {
            await foreach (var entry in files.EnumerateAsync(folder, ct))
                entries.Add(entry);
        }
        catch (UnsafePathException)
        {
            // It became a link after it was listed.
            scan.Issue(ClientIssueCodes.SymlinkSkipped, relative);
            scan.Incomplete.Add(relative);
        }
        catch (Exception e) when (IsElementFailure(e, ct))
        {
            scan.Unreadable(relative);
        }

        return entries;
    }

    /// <summary>A timeout of the file system itself fails that element, not the scan.</summary>
    private static bool IsElementFailure(Exception e, CancellationToken ct) =>
        e is IOException or UnauthorizedAccessException
        || (e is OperationCanceledException && !ct.IsCancellationRequested);

    private async Task HashAsync(Scan scan, CancellationToken ct)
    {
        var hasher = new Hasher(files, scan.Request.Limits.MaxFileBytes, _options.HashRereadAttempts);
        var toHash = scan.ToHash.OrderBy(f => f.Relative, StringComparer.Ordinal).ToArray();
        var outcomes = new HashOutcome[toHash.Length];
        await Parallel.ForAsync(
            0,
            toHash.Length,
            new ParallelOptions { MaxDegreeOfParallelism = _options.HashParallelism, CancellationToken = ct },
            async (i, token) => outcomes[i] = await hasher.HashAsync(toHash[i].Entry.Path, token));

        for (var i = 0; i < toHash.Length; i++)
            scan.Hashed(toHash[i].Relative, outcomes[i]);
    }

    private sealed class Partial
    {
        public Partial(ScanScope scope, IReadOnlyList<IndexEntry> index, PathRules rules)
        {
            var comparer = rules.CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            Directories = new(scope.Directories, comparer);
            Subtrees = new(scope.Subtrees, comparer);
            Route = new([""], comparer);
            Indexed = new(comparer);
            Listed = new(comparer);
            Folders = new(comparer);
            foreach (var target in Directories.Concat(Subtrees))
                AddWithAncestors(Route, target);
            foreach (var entry in index)
                AddWithAncestors(Indexed, entry.RelativePath[..Math.Max(entry.RelativePath.LastIndexOf('/'), 0)]);
        }

        public HashSet<string> Directories { get; }

        public HashSet<string> Subtrees { get; }

        public HashSet<string> Route { get; }

        /// <summary>Folders with something of the index below.</summary>
        public HashSet<string> Indexed { get; }

        /// <summary>Folders listed, and whether their files were looked at.</summary>
        public Dictionary<string, bool> Listed { get; }

        /// <summary>Folders seen in a listing.</summary>
        public HashSet<string> Folders { get; }

        /// <summary>Whether the walk can tell that the file of this index path is not there.</summary>
        public bool Covers(string path)
        {
            var folder = "";
            var start = 0;
            while (true)
            {
                if (!Listed.TryGetValue(folder, out var examined))
                    return false;
                var end = path.IndexOf('/', start);
                if (end < 0)
                    return examined;

                // A folder on the way that was not there is as much as a look at what it held.
                var next = path[..end];
                if (!Folders.Contains(next))
                    return examined || Route.Contains(next);
                folder = next;
                start = end + 1;
            }
        }

        private static void AddWithAncestors(HashSet<string> set, string folder)
        {
            while (folder.Length > 0 && set.Add(folder))
                folder = folder[..Math.Max(folder.LastIndexOf('/'), 0)];
            set.Add("");
        }
    }

    /// <summary>What one walk has found so far.</summary>
    private sealed class Scan(ScanRequest request, JobFilterMatcher matcher, PathRules rules, AgentFolders folders)
    {
        private const string TempPrefix = ".dc-restore-";
        private const string TempSuffix = ".tmp";

        private readonly Dictionary<string, IndexEntry> _index =
            request.Index.ToDictionary(e => e.RelativePath, StringComparer.Ordinal);

        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private readonly HashSet<string> _forgotten = new(StringComparer.Ordinal);
        private readonly HashSet<string> _forgottenFolders = new(StringComparer.Ordinal);
        private readonly List<ScanCandidate> _candidates = [];
        private readonly List<ScanIssue> _issues = [];

        /// <summary>Of a partial scan: the folders examined, and those listed to get to them.</summary>
        private readonly Partial? _partial = request.Scope is { } scope ? new Partial(scope, request.Index, rules) : null;

        public ScanRequest Request => request;

        public bool IsSubtree(string relative) => _partial?.Subtrees.Contains(relative) ?? true;

        public bool IsOnRoute(string relative) => _partial?.Route.Contains(relative) ?? true;

        public bool IsIndexed(string folder) => _partial?.Indexed.Contains(folder) ?? true;

        /// <summary>Whether the files of the folder being listed are looked at.</summary>
        public bool Listing(string relative, bool deep)
        {
            var examined = deep || _partial is null || _partial.Directories.Contains(relative);
            _partial?.Listed.TryAdd(relative, examined);
            return examined;
        }

        public void Found(string folder) => _partial?.Folders.Add(folder);

        public AgentFolders Folders => folders;

        public string? VolumeId { get; set; }

        public bool StableIdentity { get; set; }

        public int EntriesFound { get; set; }

        public List<string> Incomplete { get; } = [];

        public List<(string Relative, FsEntry Entry)> ToHash { get; } = [];

        public void Issue(string code, string relative) => _issues.Add(new ScanIssue(code, relative));

        public void Unreadable(string relative)
        {
            Issue(ClientIssueCodes.Unreadable, relative);
            Incomplete.Add(relative);
        }

        public bool IsOfTheAgent(FsEntry entry)
        {
            var comparison = rules.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return (entry.Name.StartsWith(TempPrefix, comparison) && entry.Name.EndsWith(TempSuffix, comparison))
                || folders.Contains(entry.Path)
                || (entry is { Type: FsEntryType.Directory, FileId: { } id } && folders.Is(id, entry.Device, VolumeId));
        }

        public void ForgetUnder(string relative) => _forgottenFolders.Add(relative);

        public void ForgetAll()
        {
            foreach (var path in _index.Keys)
                _forgotten.Add(path);
        }

        /// <summary>Whether the folder is to be walked into.</summary>
        public bool Directory(FsEntry entry, string relative)
        {
            if (!matcher.IsDirectoryExcluded(relative, entry.Attributes))
            {
                if (!IsValidName(entry))
                    Issue(ClientIssueCodes.InvalidName, relative);
                else if (!ProtocolPath.IsWithin(relative, request.Limits))
                    Issue(ClientIssueCodes.PathTooLong, relative);
                else
                    return true;
            }

            ForgetUnder(relative);
            return false;
        }

        /// <summary>A name the platform could not decode is not the name on disk, whatever it looks like.</summary>
        private static bool IsValidName(FsEntry entry) =>
            !entry.Attributes.HasFlag(FsEntryAttributes.UndecodableName) && ProtocolPath.IsValidName(entry.Name);

        public void Link(FsEntry entry, string relative)
        {
            if (!matcher.IsDirectoryExcluded(relative, entry.Attributes))
                Issue(ClientIssueCodes.SymlinkSkipped, relative);
            ForgetUnder(relative);
        }

        public void File(FsEntry entry, string relative)
        {
            if (!matcher.IsFileIncluded(relative, entry.Size, entry.Attributes))
            {
                Forget(relative);
                return;
            }

            if (!IsValidName(entry))
            {
                Seen(relative);
                Issue(ClientIssueCodes.InvalidName, relative);
            }
            else if (!ProtocolPath.IsWithin(relative, request.Limits))
            {
                Forget(relative);
                Issue(ClientIssueCodes.PathTooLong, relative);
            }
            else if (entry.Size > request.Limits.MaxFileBytes)
            {
                Forget(relative);
                Issue(ClientIssueCodes.TooLarge, relative);
            }
            else if (IsUnchanged(entry, relative))
            {
                Seen(relative);
            }
            else if (entry.Attributes.HasFlag(FsEntryAttributes.CloudPlaceholder))
            {
                // Reading it would download it.
                Seen(relative);
                Issue(ClientIssueCodes.CloudPlaceholderSkipped, relative);
            }
            else
            {
                ToHash.Add((relative, entry));
            }
        }

        public void Hashed(string relative, HashOutcome outcome)
        {
            if (outcome is { Entry: { } entry, Sha256: { } sha256 })
            {
                Seen(relative);
                _candidates.Add(new ScanCandidate(
                    relative, entry, entry.Size, ToMilliseconds(entry.LastWriteTimeUtc), entry.FileId, sha256));
            }
            else if (outcome.IssueCode is { } code)
            {
                Issue(code, relative);
                if (code is ClientIssueCodes.TooLarge or ClientIssueCodes.SymlinkSkipped)
                    Forget(relative);
                else
                    Seen(relative);
            }
        }

        public ScanResult Result()
        {
            // Entries whose file was not met: left out by a folder above them, or by the patterns even if already gone.
            foreach (var (path, entry) in _index)
            {
                if (_seen.Contains(path))
                    continue;
                if (IsUnderForgottenFolder(path) || !matcher.IsFileIncluded(path, entry.Size))
                    _forgotten.Add(path);
                else if (entry.State != IndexEntryState.DeletionReported && _partial?.Covers(path) == false)
                    _seen.Add(path);
            }

            return new ScanResult(
                _candidates,
                [.. _seen],
                [.. _forgotten.Order(StringComparer.Ordinal)],
                Incomplete,
                _issues,
                EntriesFound);
        }

        private void Seen(string relative) => _seen.Add(relative);

        private void Forget(string relative)
        {
            if (_index.ContainsKey(relative))
                _forgotten.Add(relative);
        }

        private bool IsUnderForgottenFolder(string path)
        {
            for (var end = path.Length; end > 0; end = path.LastIndexOf('/', end - 1))
            {
                if (_forgottenFolders.Contains(path[..end]))
                    return true;
            }

            return false;
        }

        /// <summary>Equality, not order: a time that goes back is a change too.</summary>
        private bool IsUnchanged(FsEntry entry, string relative) =>
            _index.TryGetValue(relative, out var known)
            && known.State == IndexEntryState.Confirmed
            && known.Size == entry.Size
            && ToMilliseconds(known.MTimeUtc) == ToMilliseconds(entry.LastWriteTimeUtc)
            && (!StableIdentity || known.FileIdentity == entry.FileId);

        private static DateTimeOffset ToMilliseconds(DateTimeOffset time) =>
            new(time.UtcTicks - time.UtcTicks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }
}
