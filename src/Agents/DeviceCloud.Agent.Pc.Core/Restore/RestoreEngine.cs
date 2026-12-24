using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Restore;

public sealed record RestoreEngineOptions
{
    /// <summary>Wait after a failed request before asking again.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How often an in-place restore asks for a Job that is running.</summary>
    public TimeSpan GatePollInterval { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>Restores files of the device without writing outside the destination or losing what was there.</summary>
public sealed class RestoreEngine(
    IRestoreClient client,
    IFileSystem fileSystem,
    ITrashBin trashBin,
    IAgentStateStore state,
    IJobRunGate gate,
    TimeProvider time,
    RestoreEngineOptions? options = null)
{
    private const int MaxParallel = 4;

    private readonly RestoreEngineOptions _options = options ?? new RestoreEngineOptions();

    // The state store is not asked to be thread safe.
    private readonly SemaphoreSlim _stateLock = new(1, 1);

    public static string DefaultFolderName(DateTimeOffset localNow) =>
        "DeviceCloud-Restore-" + localNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    public async Task<RestoreReport> RunAsync(RestoreRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Target is RestoreTarget.Folder folder
            && await CheckDestinationAsync(folder.Path, ct).ConfigureAwait(false) is { } rejection)
        {
            return new RestoreReport(rejection, []);
        }

        var sources = await RestoreSource.LoadAsync(state, request.RootNodeId, ct).ConfigureAwait(false);
        var stored = request.DryRun ? [] : await state.GetRestoreItemsAsync(request.CommandId, ct).ConfigureAwait(false);

        IReadOnlyList<PlannedItem> items;
        if (stored.Count > 0)
        {
            items = [.. stored.OrderBy(i => i.Seq).Select(i => new PlannedItem(i, null))];
            await DeleteOrphansAsync(items, ct).ConfigureAwait(false);
        }
        else
        {
            var plan = await new RestorePlanner(client, fileSystem, sources).PlanAsync(request, ct).ConfigureAwait(false);
            if (plan.Rejection is not null)
                return new RestoreReport(plan.Rejection, []);

            items = plan.Items;
            if (!request.DryRun && items.Count > 0)
                await state.SaveRestoreItemsAsync([.. items.Select(p => p.Item)], ct).ConfigureAwait(false);
        }

        var context = new Context(request, sources);
        if (request.DryRun)
        {
            var preview = new List<RestoreOutcome>(items.Count);
            foreach (var item in items)
                preview.Add(await PreviewAsync(context, item, ct).ConfigureAwait(false));
            return new RestoreReport(null, preview);
        }

        var leases = request.Target is RestoreTarget.InPlace
            ? await EnterJobsAsync(sources, items, ct).ConfigureAwait(false)
            : [];
        try
        {
            return new RestoreReport(null, await ExecuteAsync(context, items, ct).ConfigureAwait(false));
        }
        finally
        {
            foreach (var lease in leases)
                lease.Dispose();
        }
    }

    private async Task<RestoreRejection?> CheckDestinationAsync(LocalPath destination, CancellationToken ct)
    {
        try
        {
            if (await fileSystem.StatAsync(destination, ct).ConfigureAwait(false) is null)
                return null;

            await using var handle = await fileSystem.OpenDestinationRootAsync(destination, ct).ConfigureAwait(false);
            return null;
        }
        catch (UnsafePathException e)
        {
            return new RestoreRejection(
                e.Reason switch
                {
                    UnsafePathReason.Link => RestoreReasons.ReparsePointInPath,
                    UnsafePathReason.NotADirectory => RestoreReasons.NotADirectory,
                    _ => RestoreReasons.DestinationWritableByOthers,
                },
                destination);
        }
        catch (UnauthorizedAccessException)
        {
            return new RestoreRejection(RestoreReasons.AccessDenied, destination);
        }
    }

    private async Task<IReadOnlyList<IDisposable>> EnterJobsAsync(
        IReadOnlyList<RestoreSource> sources, IReadOnlyList<PlannedItem> items, CancellationToken ct)
    {
        var names = items.Select(p => FirstSegment(p.Item.ServerPath)).ToHashSet(StringComparer.Ordinal);
        var jobs = sources.Where(s => names.Contains(s.Name)).Select(s => s.JobId).Distinct().ToList();

        while (true)
        {
            var leases = new List<IDisposable>(jobs.Count);
            foreach (var job in jobs)
            {
                if (gate.TryEnter(job) is not { } lease)
                    break;
                leases.Add(lease);
            }

            if (leases.Count == jobs.Count)
                return leases;

            // All or none, so that two restores cannot wait for each other.
            foreach (var lease in leases)
                lease.Dispose();
            await Task.Yield();
            await Task.Delay(_options.GatePollInterval, time, ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<RestoreOutcome>> ExecuteAsync(
        Context context, IReadOnlyList<PlannedItem> items, CancellationToken ct)
    {
        var outcomes = new RestoreOutcome[items.Count];
        var queue = new ConcurrentQueue<int>(Enumerable.Range(0, items.Count));
        var active = Math.Clamp(context.Request.MaxConcurrentDownloads, 1, MaxParallel);
        ExceptionDispatchInfo? failure = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);

        async Task WorkAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested && queue.TryDequeue(out var index))
                {
                    var busy = false;
                    outcomes[index] = await ProcessAsync(context, items[index], () => busy = true, stop.Token)
                        .ConfigureAwait(false);

                    // The server said it has too many downloads: one worker less, as long as one is left.
                    var others = Volatile.Read(ref active);
                    if (busy && others > 1 && Interlocked.CompareExchange(ref active, others - 1, others) == others)
                        return;
                }
            }
#pragma warning disable CA1031 // The first failure is rethrown once every worker has stopped.
            catch (Exception e)
#pragma warning restore CA1031
            {
                if (!stop.IsCancellationRequested)
                    Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(e), null);
                await stop.CancelAsync().ConfigureAwait(false);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, active).Select(_ => WorkAsync()).ToList()).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        failure?.Throw();
        return outcomes;
    }

    private async Task<RestoreOutcome> ProcessAsync(Context context, PlannedItem planned, Action busy, CancellationToken ct)
    {
        var item = planned.Item;
        if (item.State == RestoreItemState.Done)
            return Outcome(planned, Recorded(item.Reason));

        Result result;
        try
        {
            result = Locate(context, planned, out var root, out var segments) is { } reason
                ? new Result(RestoreItemState.Failed, reason)
                : await RestoreAsync(context, planned, root!, segments, busy, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            result = FromFailure(e);
        }

        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await state.SaveRestoreItemsAsync([item with { State = result.State, Reason = Mark(result) }], ct).ConfigureAwait(false);
        }
        finally
        {
            _stateLock.Release();
        }

        return Outcome(planned, result);
    }

    private static RestoreOutcome Outcome(PlannedItem planned, Result result) => new(
        planned.Item.ServerPath,
        planned.Item.LocalPath.Length == 0 ? null : new LocalPath(planned.Item.LocalPath),
        planned.IsFolder,
        result.State,
        result.Reason,
        result.Replaced,
        result.Unchanged);

    // What happened to a file that was done is kept in its reason, so a resumed restore counts it the same.
    private const string UnchangedMark = "unchanged";
    private const string TrashedMark = "trashed";
    private const string RenamedMark = "renamed";

    private static string? Mark(Result result) => result switch
    {
        { State: not RestoreItemState.Done } => result.Reason,
        { Unchanged: true } => UnchangedMark,
        { Replaced.Location: ReplacedFileLocation.Trash } => TrashedMark,
        { Replaced.Location: ReplacedFileLocation.Renamed } => RenamedMark,
        _ => result.Reason,
    };

    private static Result Recorded(string? mark) => new(
        RestoreItemState.Done,
        Replaced: mark switch
        {
            TrashedMark => new ReplacedFile(ReplacedFileLocation.Trash, null),
            RenamedMark => new ReplacedFile(ReplacedFileLocation.Renamed, null),
            _ => null,
        },
        Unchanged: mark == UnchangedMark);

    private static Result FromFailure(Exception e) => e switch
    {
        UnsafePathException { Reason: UnsafePathReason.Link } => new(RestoreItemState.Failed, RestoreReasons.ReparsePointInPath),
        UnsafePathException { Reason: UnsafePathReason.NotADirectory } => new(RestoreItemState.Skipped, RestoreReasons.Exists),
        UnsafePathException => new(RestoreItemState.Failed, RestoreReasons.DestinationWritableByOthers),
        UnauthorizedAccessException => new(RestoreItemState.Failed, RestoreReasons.AccessDenied),

        // ENOSPC, ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL.
        _ when (e.HResult & 0xFFFF) is 28 or 112 or 39 => new(RestoreItemState.Failed, RestoreReasons.DiskFull),
        _ => new(RestoreItemState.Failed, RestoreReasons.WriteFailed),
    };

    /// <summary>The folder the item must stay in and its path inside it; otherwise, why it has none.</summary>
    private static string? Locate(Context context, PlannedItem planned, out LocalPath? root, out string[] segments)
    {
        var item = planned.Item;
        var inPlace = context.Request.Target is RestoreTarget.InPlace;
        root = null;
        segments = [];
        if (item.LocalPath.Length == 0)
            return RestoreReasons.SourceNotConfigured;

        var local = new LocalPath(item.LocalPath);
        if (context.Request.Target is RestoreTarget.Folder folder)
        {
            root = folder.Path;
        }
        else
        {
            var name = FirstSegment(item.ServerPath);
            if (context.Sources.FirstOrDefault(s => s.Name == name) is not { } source)
                return RestoreReasons.SourceNotConfigured;

            var parent = source.ClientPath.Parent;
            var fileOfSource = parent is not null && !planned.IsFolder && local.Parent == parent
                && item.ServerPath == source.Name + "/" + source.ClientPath.Name;
            var folderOfFileSource = planned.IsFolder && local == parent;
            root = fileOfSource || folderOfFileSource ? parent : source.ClientPath;
        }

        if (local == root)
            return planned.IsFolder && inPlace ? null : RestoreReasons.PathOutsideDestination;

        var separator = root!.Value[^1] is '/' or '\\' ? "" : root.Value.StartsWith('/') ? "/" : "\\";
        var prefix = root.Value + separator;
        if (!local.Value.StartsWith(prefix, StringComparison.Ordinal))
            return RestoreReasons.PathOutsideDestination;

        segments = local.Value[prefix.Length..].Split(prefix[^1]);
        return segments.Any(s => s is "" or "." or "..") ? RestoreReasons.PathOutsideDestination : null;
    }

    private async Task<Result> RestoreAsync(
        Context context, PlannedItem planned, LocalPath root, string[] segments, Action busy, CancellationToken ct)
    {
        // Each folder is opened from the one above, so a link put in the way cannot take the write elsewhere.
        var dir = await OpenRootAsync(root, ct).ConfigureAwait(false);
        try
        {
            var folders = planned.IsFolder ? segments.Length : segments.Length - 1;
            for (var i = 0; i < folders; i++)
            {
                var child = await fileSystem.OpenOrCreateChildDirectoryAsync(dir, segments[i], ct).ConfigureAwait(false);
                await dir.DisposeAsync().ConfigureAwait(false);
                dir = child;
            }

            return planned.IsFolder
                ? new Result(RestoreItemState.Done)
                : await RestoreFileAsync(context, planned, dir, segments[^1], busy, ct).ConfigureAwait(false);
        }
        finally
        {
            await dir.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<DirectoryHandle> OpenRootAsync(LocalPath root, CancellationToken ct)
    {
        var missing = new Stack<string>();
        var existing = root;
        while (existing.Parent is { } parent && await fileSystem.StatAsync(existing, ct).ConfigureAwait(false) is null)
        {
            missing.Push(existing.Name);
            existing = parent;
        }

        var dir = await fileSystem.OpenDestinationRootAsync(existing, ct).ConfigureAwait(false);
        while (missing.TryPop(out var name))
        {
            await using var above = dir;
            dir = await fileSystem.OpenOrCreateChildDirectoryAsync(above, name, ct).ConfigureAwait(false);
        }

        return dir;
    }

    private async Task<Result> RestoreFileAsync(
        Context context, PlannedItem planned, DirectoryHandle dir, string name, Action busy, CancellationToken ct)
    {
        var item = planned.Item;
        var existing = await fileSystem.StatAsync(dir, name, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.Type == FsEntryType.File && existing.Size == item.Size
                && await HashAsync(dir, name, ct).ConfigureAwait(false) == BareHash(item.Sha256))
            {
                // Edited while it was read: the hash is not of what is there now.
                var after = await fileSystem.StatAsync(dir, name, ct).ConfigureAwait(false);
                if (after is not null && after.FileId == existing.FileId && after.Size == existing.Size
                    && after.LastWriteTimeUtc == existing.LastWriteTimeUtc)
                {
                    await MarkIndexAsync(context, planned, existing, ct).ConfigureAwait(false);
                    return new Result(RestoreItemState.Done, Unchanged: true);
                }
            }

            if (!context.Request.Overwrite || !CanReplace(existing))
                return new Result(RestoreItemState.Skipped, RestoreReasons.Exists);
        }

        var key = JournalKey(item);
        var temp = await fileSystem.CreateTempAsync(dir, ct).ConfigureAwait(false);
        try
        {
            // So that a temporary left by a crash can be told apart from any file of the user.
            await SetConfigAsync(key, JsonSerializer.Serialize(new Journal(dir.Path.Value, temp.TempName)), ct).ConfigureAwait(false);

            var download = new RestoreDownload(client, time, _options.RetryDelay, busy);
            if (await download.RunAsync(item.VersionId, item.Size, item.Sha256, temp.Content, ct).ConfigureAwait(false) is { } reason)
                return new Result(RestoreItemState.Failed, reason);

            var mtime = item.SourceMTime == DateTimeOffset.MinValue ? time.GetUtcNow() : item.SourceMTime;
            var result = await PlaceAsync(context, item, temp, dir, name, mtime, ct).ConfigureAwait(false);

            // Marked only if it is still as it was placed. A volume that rounds dates is left out: the next copy reads it again.
            if (result.State == RestoreItemState.Done
                && await fileSystem.StatAsync(dir, name, ct).ConfigureAwait(false) is { Type: FsEntryType.File } placed
                && placed.Size == item.Size
                && placed.LastWriteTimeUtc.ToUnixTimeMilliseconds() == mtime.ToUnixTimeMilliseconds())
            {
                await MarkIndexAsync(context, planned, placed, ct).ConfigureAwait(false);
            }

            return result;
        }
        finally
        {
            await temp.DisposeAsync().ConfigureAwait(false);
            await SetConfigAsync(key, null, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static bool CanReplace(FsEntry entry) => entry.Type is FsEntryType.File or FsEntryType.Link;

    /// <summary>Gives the verified temporary its name, after moving out of the way what had it.</summary>
    private async Task<Result> PlaceAsync(
        Context context, RestoreItem item, WriteHandle temp, DirectoryHandle dir, string name, DateTimeOffset mtime, CancellationToken ct)
    {
        var existing = await fileSystem.StatAsync(dir, name, ct).ConfigureAwait(false);
        var trashed = false;
        string? renamed = null;
        if (existing is not null)
        {
            if (!context.Request.Overwrite || !CanReplace(existing))
                return new Result(RestoreItemState.Skipped, RestoreReasons.Exists);

            trashed = existing.Type == FsEntryType.File && await TryTrashAsync(dir, name, ct).ConfigureAwait(false);
            if (!trashed)
                renamed = await RenameAsideAsync(dir, name, ct).ConfigureAwait(false);
        }

        var replaced = trashed ? new ReplacedFile(ReplacedFileLocation.Trash, null)
            : renamed is null ? null
            : new ReplacedFile(ReplacedFileLocation.Renamed, dir.Path.Append(renamed));
        try
        {
            // Never replacing: whatever has the name now was put there after the check.
            await fileSystem.CommitTempAsync(temp, dir, name, replace: false, mtime, ct).ConfigureAwait(false);
            return new Result(RestoreItemState.Done, Replaced: replaced);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var appeared = await fileSystem.StatAsync(dir, name, ct).ConfigureAwait(false) is not null;
            if (renamed is not null && !appeared)
            {
                try
                {
                    await fileSystem.RenameAsync(dir, renamed, name, ct).ConfigureAwait(false);
                    replaced = null;
                }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException)
                {
                    // It stays under the other name, which the report gives.
                }
            }

            var result = appeared ? new Result(RestoreItemState.Skipped, RestoreReasons.Exists) : FromFailure(e);
            return result with { Replaced = replaced };
        }
    }

    /// <summary>True only if the file is no longer there.</summary>
    private async Task<bool> TryTrashAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        try
        {
            // The trash takes a path: it must still lead to the file of the open folder.
            var path = dir.Path.Append(name);
            var byPath = await fileSystem.StatAsync(path, ct).ConfigureAwait(false);
            var byHandle = await fileSystem.StatAsync(dir, name, ct).ConfigureAwait(false);
            if (byPath?.FileId is null || byPath.FileId != byHandle?.FileId
                || await trashBin.MoveToTrashAsync(path, ct).ConfigureAwait(false) != TrashResult.Moved)
            {
                return false;
            }
        }
#pragma warning disable CA1031 // Whatever the trash of the system throws, what counts is whether the file is still there.
        catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
        {
        }

        return await fileSystem.StatAsync(dir, name, ct).ConfigureAwait(false) is null;
    }

    private async Task<string> RenameAsideAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        var tail = ".dc-replaced-" + time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var candidate = RestoreNames.Append(name, tail, fileSystem.Rules);
        for (var n = 1; n < 100 && await fileSystem.StatAsync(dir, candidate, ct).ConfigureAwait(false) is not null; n++)
            candidate = RestoreNames.Append(name, $"{tail} ({n.ToString(CultureInfo.InvariantCulture)})", fileSystem.Rules);

        await fileSystem.RenameAsync(dir, name, candidate, ct).ConfigureAwait(false);
        return candidate;
    }

    private async Task<string?> HashAsync(DirectoryHandle dir, string name, CancellationToken ct)
    {
        try
        {
            await using var file = await fileSystem.OpenReadAsync(dir, name, ct).ConfigureAwait(false);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(file.Content, ct).ConfigureAwait(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It cannot be compared: it counts as a different file.
            return null;
        }
    }

    private static string BareHash(string sha256) =>
        sha256.StartsWith(ContentHash.Prefix, StringComparison.Ordinal) ? sha256[ContentHash.Prefix.Length..] : sha256;

    private static string FirstSegment(string serverPath)
    {
        var slash = serverPath.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? serverPath : serverPath[..slash];
    }

    /// <summary>A file restored onto its own place in a source is already backed up.</summary>
    /// <param name="file">The file as it was when it was known to have the restored content.</param>
    private async Task MarkIndexAsync(Context context, PlannedItem planned, FsEntry file, CancellationToken ct)
    {
        // A trashed item must be uploaded again, so it is left out; when in doubt, too.
        if (planned.Trashed ?? context.Request.IncludeTrash)
            return;

        var item = planned.Item;
        var all = item.ServerPath.Split('/');
        var relative = string.Join('/', all[1..]);
        var matches = context.Sources.Where(s => s.Name == all[0] && all.Length > 1 && IsOwnPlace(s, all[1..], item.LocalPath)).ToList();
        if (matches.Count == 0)
            return;

        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var source in matches)
            {
                var previous = await state.GetIndexEntryAsync(source.JobId, source.Name, relative, ct).ConfigureAwait(false);
                await state.SaveIndexEntriesAsync(
                    [
                        new IndexEntry(
                            source.JobId, source.Name, relative, file.Size, file.LastWriteTimeUtc, BareHash(item.Sha256),
                            file.FileId, IndexEntryState.Confirmed, null, previous?.LastSeenScanId ?? Guid.Empty, time.GetUtcNow()),
                    ],
                    ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private static bool IsOwnPlace(RestoreSource source, string[] rest, string localPath)
    {
        if (rest is [var only] && only == source.ClientPath.Name && localPath == source.ClientPath.Value)
            return true;

        var expected = source.ClientPath;
        foreach (var segment in rest)
        {
            if (segment is "" or "." or ".." || segment.Contains('/', StringComparison.Ordinal)
                || (!expected.Value.StartsWith('/') && segment.Contains('\\', StringComparison.Ordinal)))
                return false;
            expected = expected.Append(segment);
        }

        return expected.Value == localPath;
    }

    private async Task<RestoreOutcome> PreviewAsync(Context context, PlannedItem planned, CancellationToken ct)
    {
        Result result;
        try
        {
            result = Locate(context, planned, out var root, out var segments) is { } reason
                ? new Result(RestoreItemState.Failed, reason)
                : await InspectAsync(context, planned, root!, segments, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            result = FromFailure(e);
        }

        return Outcome(planned, result);
    }

    private async Task<Result> InspectAsync(
        Context context, PlannedItem planned, LocalPath root, string[] segments, CancellationToken ct)
    {
        var path = root;
        for (var i = -1; i < segments.Length; i++)
        {
            if (i >= 0)
                path = path.Append(segments[i]);

            if (await fileSystem.StatAsync(path, ct).ConfigureAwait(false) is not { } entry)
                return new Result(RestoreItemState.Pending);

            var target = i == segments.Length - 1 && !planned.IsFolder;
            if (!target && entry.Type == FsEntryType.Link)
                return new Result(RestoreItemState.Failed, RestoreReasons.ReparsePointInPath);
            if (!target && entry.Type != FsEntryType.Directory)
                return new Result(RestoreItemState.Skipped, RestoreReasons.Exists);
            if (target)
            {
                return new Result(
                    context.Request.Overwrite && CanReplace(entry) ? RestoreItemState.Pending : RestoreItemState.Skipped,
                    RestoreReasons.Exists);
            }
        }

        return new Result(RestoreItemState.Pending);
    }

    /// <summary>Deletes the temporaries that this restore recorded and did not get to remove.</summary>
    private async Task DeleteOrphansAsync(IReadOnlyList<PlannedItem> items, CancellationToken ct)
    {
        foreach (var planned in items)
        {
            var key = JournalKey(planned.Item);
            if (await state.GetConfigAsync(key, ct).ConfigureAwait(false) is not { } json)
                continue;

            try
            {
                var journal = JsonSerializer.Deserialize<Journal>(json);
                if (journal is { Dir: not null, Name: not null }
                    && journal.Name.StartsWith(".dc-restore-", StringComparison.Ordinal)
                    && journal.Name.EndsWith(".tmp", StringComparison.Ordinal))
                {
                    await using var dir = await fileSystem.OpenDestinationRootAsync(new LocalPath(journal.Dir), ct).ConfigureAwait(false);
                    if (await fileSystem.StatAsync(dir, journal.Name, ct).ConfigureAwait(false) is { Type: FsEntryType.File })
                        await fileSystem.DeleteFileAsync(dir, journal.Name, ct).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is DirectoryNotFoundException or UnsafePathException or JsonException or ArgumentException)
            {
                // The folder is gone or is no longer ours: there is nothing safe to delete.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Kept in the journal to try again.
                continue;
            }

            await state.SetConfigAsync(new Dictionary<string, string?> { [key] = null }, ct).ConfigureAwait(false);
        }
    }

    private static string JournalKey(RestoreItem item) =>
        $"restoreTemp:{item.CommandId:D}:{item.Seq.ToString(CultureInfo.InvariantCulture)}";

    private async Task SetConfigAsync(string key, string? value, CancellationToken ct)
    {
        await _stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await state.SetConfigAsync(new Dictionary<string, string?> { [key] = value }, ct).ConfigureAwait(false);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private sealed record Context(RestoreRequest Request, IReadOnlyList<RestoreSource> Sources);

    private sealed record Result(RestoreItemState State, string? Reason = null, ReplacedFile? Replaced = null, bool Unchanged = false);

    private sealed record Journal(
        [property: System.Text.Json.Serialization.JsonPropertyName("dir")] string Dir,
        [property: System.Text.Json.Serialization.JsonPropertyName("name")] string Name);
}
