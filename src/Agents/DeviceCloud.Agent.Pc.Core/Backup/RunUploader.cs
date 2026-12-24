using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Runtime.ExceptionServices;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>
/// Sends the files of a run whose plan is closed (agente-pc.md 4.9). It returns when no upload is left to try; each
/// result is saved with its index row as soon as it is known.
/// </summary>
internal sealed class RunUploader(
    IBackupProtocolClient client,
    ITusUploader tus,
    IAgentStateStore state,
    IFileSystem files,
    TransferGate gate,
    TimeProvider time,
    RunOptions options,
    Action<string>? log,
    CancellationToken stop = default)
{
    private const string FailedResult = "upload_failed";
    private const string ClientErrorResult = "client_error";
    private const string Created = "created";
    private const string Superseded = "superseded";
    private const string Skipped = "skipped";
    private const string MtimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private const int MaxParallel = 4;
    private const int MaxAttempts = 3;

    // The server skips a file that keeps changing before this; it only bounds the loop.
    private const int MaxReplans = 5;
    private const long MinChunkBytes = 256 * 1024;

    // So many retryable rejections with no success between them are the server, not the files.
    private const int MaxFailuresInARow = 3;

    private int _issueSeq;
    private int _failuresInARow;
    private ProtocolException? _retryable;

    /// <summary>Whether the answer may mean that the whole run is over.</summary>
    public static bool MayHaveEnded(ProtocolException e) =>
        e.Status == HttpStatusCode.Gone
        || e.Code is ProtocolErrorCodes.RunNotActive or ProtocolErrorCodes.RunNotFound or ProtocolErrorCodes.JobNotFound;

    public async Task UploadAsync(LocalRun run, AgentJob job, ProtocolLimits limits, CancellationToken ct)
    {
        _issueSeq = (await state.GetRunIssuesAsync(run.Id, ct)).Select(i => i.Seq + 1).DefaultIfEmpty().Max();
        await AdoptPendingAsync(run, ct);

        while (true)
        {
            var left = (await state.GetRunEntriesAsync(run.Id, ct))
                .Where(e => e.Result == FileEntryResults.Upload && e.Attempts < MaxAttempts)
                // Those never tried go first: a few broken files must not keep the rest from their turn.
                .OrderBy(e => e.Attempts).ThenBy(e => e.Seq)
                .ToList();
            if (left.Count == 0)
                return;

            await SendAsync(run, job, limits, left, ct);
            if (_retryable is { } failure)
                ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>
    /// Takes into the run what the server still waits for: a run found on the server without local entries, and the
    /// uploads renewed by a replan whose answer was not saved.
    /// </summary>
    private async Task AdoptPendingAsync(LocalRun run, CancellationToken ct)
    {
        var entries = await state.GetRunEntriesAsync(run.Id, ct);
        var known = entries.Where(e => e.EntryId is not null).ToDictionary(e => e.EntryId!.Value);
        var next = entries.Select(e => e.Seq + 1).DefaultIfEmpty().Max();
        var changed = new List<LocalRunEntry>();
        await foreach (var pending in client.ListPendingUploadsAsync(run.ServerRunId!.Value, ct))
        {
            var hex = pending.Sha256.StartsWith(ContentHash.Prefix, StringComparison.Ordinal)
                ? pending.Sha256[ContentHash.Prefix.Length..]
                : pending.Sha256;
            if (!known.TryGetValue(pending.EntryId, out var entry))
            {
                changed.Add(new LocalRunEntry(
                    run.Id, next++, pending.Source, pending.Path, PlanEntryKind.File, pending.Size, null, hex, pending.EntryId,
                    FileEntryResults.Upload, pending.UploadId, null, 0));
            }
            else if (entry.Result == FileEntryResults.Upload && entry.UploadId != pending.UploadId)
            {
                changed.Add(entry with { Size = pending.Size, MTimeUtc = null, Sha256 = hex, UploadId = pending.UploadId, TusLocation = null });
            }
        }

        if (changed.Count > 0)
            await state.SaveRunEntriesAsync(changed, ct);
    }

    /// <summary>One try of each entry, a few at a time. A failure stops new ones, never those on their way.</summary>
    private async Task SendAsync(LocalRun run, AgentJob job, ProtocolLimits limits, List<LocalRunEntry> entries, CancellationToken ct)
    {
        var queue = new ConcurrentQueue<LocalRunEntry>(entries);
        ExceptionDispatchInfo? fatal = null;

        async Task Work()
        {
            while (Volatile.Read(ref fatal) is null && Volatile.Read(ref _failuresInARow) < MaxFailuresInARow
                && queue.TryDequeue(out var entry))
            {
                try
                {
                    await SendOneAsync(run, job, limits, entry, ct);
                }
                catch (Exception e)
                {
                    Interlocked.CompareExchange(ref fatal, ExceptionDispatchInfo.Capture(e), null);
                }
            }
        }

        var parallel = Math.Clamp(limits.MaxConcurrentUploads, 1, MaxParallel);
        await Task.WhenAll(Enumerable.Range(0, parallel).Select(_ => Task.Run(Work, CancellationToken.None)));
        fatal?.Throw();
    }

    private async Task SendOneAsync(LocalRun run, AgentJob job, ProtocolLimits limits, LocalRunEntry entry, CancellationToken ct)
    {
        for (var replans = 0; replans <= MaxReplans; replans++)
        {
            stop.ThrowIfCancellationRequested();
            using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct, stop))
                await gate.PassAsync(waiting.Token);
            if (job.Sources.FirstOrDefault(s => s.Name == entry.SourceName) is not { } source)
            {
                await ClientErrorAsync(run, entry, ClientIssueCodes.SourceNotFound, ct);
                return;
            }

            var root = new LocalPath(source.ClientPath);
            var content = new UploadSource(files, root, entry.RelativePath, entry.Size!.Value);
            FsEntry found;
            TusUploadResult result;
            try
            {
                if (await SourceFiles.FindAsync(files, root, entry.RelativePath, ct) is not { } file)
                {
                    await ClientErrorAsync(run, entry, ClientIssueCodes.SourceNotFound, ct);
                    return;
                }

                found = file.Entry;

                // An adopted entry has no time of its own: the one of the file is the only one there is.
                var mtime = entry.MTimeUtc ?? found.LastWriteTimeUtc;
                var chunk = gate.Rate is { } rate
                    ? Math.Min(options.UploadChunkMaxBytes, Math.Max(MinChunkBytes, rate * 60))
                    : options.UploadChunkMaxBytes;
                var request = new TusUploadRequest(
                    entry.UploadId!, run.ServerRunId!.Value, $"{entry.SourceName}/{entry.RelativePath}",
                    ContentHash.Prefix + entry.Sha256, entry.Size!.Value, mtime, limits.MaxPatchBytes, chunk,
                    entry.TusLocation is { } saved ? new Uri(saved, UriKind.RelativeOrAbsolute) : null,
                    async (location, token) =>
                    {
                        entry = entry with { TusLocation = location.OriginalString };
                        await state.SaveRunEntriesAsync([entry], token);
                    }, stop);
                entry = entry with { MTimeUtc = mtime };
                result = (await tus.UploadAsync(request, content, gate, null, ct)).Result;
            }
            catch (Exception e) when (!ct.IsCancellationRequested && (content.Error ?? e) is var cause && IssueOf(cause, content.Error) is { } code)
            {
                await ClientErrorAsync(run, entry, code, ct);
                return;
            }
            catch (InvalidDataException)
            {
                await CountAsync(entry, ct);
                return;
            }
            // A rejected credential is not about this file: it ends the whole pass and leaves every entry pending.
            catch (ProtocolException e) when (e.Status != HttpStatusCode.Unauthorized && e.Code != "invalid_grant")
            {
                await RejectedAsync(run, entry, e, ct);
                return;
            }

            switch (result)
            {
                case TusUploadResult.Created or TusUploadResult.Unchanged or TusUploadResult.Superseded:
                    var name = result switch
                    {
                        TusUploadResult.Created => Created,
                        TusUploadResult.Unchanged => FileEntryResults.Unchanged,
                        _ => Superseded,
                    };
                    await ConfirmAsync(run, entry, name, found, ct);
                    return;

                case TusUploadResult.Gone:
                    var gone = new ProtocolException(HttpStatusCode.Gone, ProtocolErrorCodes.UploadGone, false, null, null);
                    if (!await IsAliveAsync(run, ct))
                        throw gone;
                    await CountAsync(entry, ct);
                    return;

                default:
                    if (await ReplanAsync(run, limits, entry, root, ct) is not { } replanned)
                        return;
                    entry = replanned;
                    break;
            }
        }

        await SaveAsync(entry with { Result = Skipped }, ct);
    }

    /// <summary>The issue of a file that could not be read; null if the failure is not about the file.</summary>
    private static string? IssueOf(Exception cause, Exception? readError) => cause switch
    {
        FileLockedException => ClientIssueCodes.FileLocked,
        UnsafePathException => ClientIssueCodes.SymlinkSkipped,
        FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException => ClientIssueCodes.Unreadable,
        _ when readError is not null => ClientIssueCodes.Unreadable,
        _ => null,
    };

    /// <summary>The server rejected the content: what is on disk now is planned again. Null when the entry is settled.</summary>
    private async Task<LocalRunEntry?> ReplanAsync(
        LocalRun run, ProtocolLimits limits, LocalRunEntry entry, LocalPath root, CancellationToken ct)
    {
        HashOutcome outcome;
        try
        {
            if (await SourceFiles.FindAsync(files, root, entry.RelativePath, ct) is not { } file)
            {
                await ClientErrorAsync(run, entry, ClientIssueCodes.SourceNotFound, ct);
                return null;
            }

            var hasher = new Hasher(files, limits.MaxFileBytes, new ScanOptions().HashRereadAttempts);
            outcome = await hasher.HashAsync(file.Path, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IssueOf(e, e) is { } code)
        {
            await ClientErrorAsync(run, entry, code, ct);
            return null;
        }

        if (outcome.Sha256 is null)
        {
            await ClientErrorAsync(run, entry, outcome.IssueCode ?? ClientIssueCodes.Unreadable, ct);
            return null;
        }

        var current = outcome.Entry!;
        ReplanResponse answer;
        try
        {
            answer = await client.ReplanAsync(
                run.ServerRunId!.Value,
                new ReplanRequest(
                    entry.EntryId!.Value, current.Size,
                    current.LastWriteTimeUtc.UtcDateTime.ToString(MtimeFormat, CultureInfo.InvariantCulture),
                    ContentHash.Prefix + outcome.Sha256),
                ct);
        }
        catch (ProtocolException e) when (e.Code == ProtocolErrorCodes.EntryNotReplannable)
        {
            await CountAsync(entry, ct);
            return null;
        }

        var updated = entry with { Size = current.Size, MTimeUtc = current.LastWriteTimeUtc, Sha256 = outcome.Sha256 };
        if (answer.Result == FileEntryResults.Upload)
        {
            updated = updated with { UploadId = answer.UploadId, TusLocation = null };
            await SaveAsync(updated, ct);
            return updated;
        }

        if (answer.Result is FileEntryResults.Unchanged or FileEntryResults.Link)
            await ConfirmAsync(run, updated, answer.Result, current, ct);
        else
            await SaveAsync(updated with { Result = Skipped }, ct);
        return null;
    }

    private async Task RejectedAsync(LocalRun run, LocalRunEntry entry, ProtocolException e, CancellationToken ct)
    {
        if (MayHaveEnded(e))
        {
            if (!await IsAliveAsync(run, ct))
                ExceptionDispatchInfo.Throw(e);
            await CountAsync(entry, ct);
        }
        else if (e.Code != ProtocolErrorCodes.QuotaExceeded
            && (e.Retryable || e.Status == HttpStatusCode.TooManyRequests || (int)e.Status >= 500))
        {
            await CountAsync(entry, ct);
            _retryable = e;
            Interlocked.Increment(ref _failuresInARow);
        }
        else
        {
            log?.Invoke($"Upload {entry.UploadId} rejected: {e.Message}");
            await SaveAsync(entry with { Result = FailedResult }, ct);
        }
    }

    private async Task<bool> IsAliveAsync(LocalRun run, CancellationToken ct) =>
        (await client.GetRunAsync(run.ServerRunId!.Value, ct)).State is RunState.Planning or RunState.Uploading;

    private Task CountAsync(LocalRunEntry entry, CancellationToken ct) =>
        SaveAsync(
            entry with { Attempts = entry.Attempts + 1, Result = entry.Attempts + 1 >= MaxAttempts ? FailedResult : entry.Result }, ct);

    private Task SaveAsync(LocalRunEntry entry, CancellationToken ct) => state.SaveRunEntriesAsync([entry], ct);

    private async Task ClientErrorAsync(LocalRun run, LocalRunEntry entry, string code, CancellationToken ct)
    {
        var seq = Interlocked.Increment(ref _issueSeq) - 1;
        await state.AddRunIssuesAsync([new LocalRunIssue(run.Id, seq, entry.SourceName, entry.RelativePath, code)], ct);
        await SaveAsync(entry with { Result = ClientErrorResult }, ct);
    }

    /// <summary>The index takes what was sent; the identity of the file only if it still was that content.</summary>
    private Task ConfirmAsync(LocalRun run, LocalRunEntry entry, string result, FsEntry found, CancellationToken ct)
    {
        Interlocked.Exchange(ref _failuresInARow, 0);
        var same = found.Size == entry.Size && Milliseconds(found.LastWriteTimeUtc) == Milliseconds(entry.MTimeUtc!.Value);
        return state.SaveEntryResultsAsync(
            [entry with { Result = result }],
            [new IndexEntry(
                run.JobId, entry.SourceName, entry.RelativePath, entry.Size!.Value, entry.MTimeUtc!.Value, entry.Sha256!,
                same ? found.FileId : null, IndexEntryState.Confirmed, result, run.ScanId, time.GetUtcNow())],
            ct);

        static long Milliseconds(DateTimeOffset value) => value.ToUnixTimeMilliseconds();
    }
}
