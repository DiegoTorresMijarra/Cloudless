using DeviceCloud.Agent.Pc.Core.Scheduling;
using System.Globalization;
using System.Net;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>
/// Takes one job from opening its run to closing its plan (agente-pc.md 4.8, 4.9 and 4.12). Every step is saved before the
/// server is told of it, so that calling <see cref="RunAsync"/> again after any cut carries on where it was. A network
/// failure or a retryable answer propagates to the caller and leaves the run as it is.
/// </summary>
public sealed class RunCoordinator(
    IBackupProtocolClient client,
    IAgentStateStore state,
    IFileSystem files,
    IProcessEnvironment environment,
    TimeProvider time,
    RunOptions? options = null,
    Action<string>? log = null,
    SourceWatches? watches = null)
{
    internal const string LinkResult = "link_pending";
    private const string WithdrawnResult = "withdrawn";
    private const string QuotaNote = "quota_exceeded:";
    private const string MtimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private const int MaxBatchEntries = 1000;
    private const int MaxCloseAttempts = 3;
    private const int MaxOpenAttempts = 3;

    private readonly RunOptions _options = options ?? new();
    private readonly SafeSourceScanner _scanner = new(files, environment, time);
    private readonly DeletionVerifier _verifier = new(files);

    // Identities of the files scanned by this instance; after a restart the index keeps none, which only means a reread.
    private readonly Dictionary<(string Source, string Path), FileId> _identities = [];
    private readonly List<(WatchTicket Ticket, SourceScanResult Result)> _watched = [];

    /// <summary>The job's sources changed under a saved plan: the run is given up and planned again.</summary>
    private sealed class PlanOutdated : Exception;

    public async Task<PlanningResult> RunAsync(AgentJob job, ProtocolLimits limits, RunTrigger trigger, CancellationToken ct,
        CancellationToken stop = default)
    {
        // What one scan saw says nothing about the next one.
        _identities.Clear();
        // A plan can be cut anywhere, it is made again; a batch in course is finished.
        using var planning = CancellationTokenSource.CreateLinkedTokenSource(ct, stop);
        for (var attempt = 1; attempt <= MaxOpenAttempts; attempt++)
        {
            RunDto server;
            try
            {
                server = await client.OpenRunAsync(new OpenRunRequest(job.Id, trigger), ct);
            }
            catch (ProtocolException e) when (e.Code is ProtocolErrorCodes.JobDisabled or ProtocolErrorCodes.JobTargetUnavailable
                or ProtocolErrorCodes.JobNotAuthorized or ProtocolErrorCodes.RunLimitExceeded or ProtocolErrorCodes.JobNotFound)
            {
                return new PlanningResult(PlanningStatus.Rejected, null, e.Code, e.RetryAfter);
            }

            var run = await ResumeAsync(job, server, trigger, ct);
            if (run is null)
                continue;
            if (run.Phase is LocalRunPhase.Uploading or LocalRunPhase.Completing)
                return new PlanningResult(PlanningStatus.ReadyToUpload, run.Id);

            try
            {
                if (run.Phase == LocalRunPhase.Scanning)
                    run = await PlanAsync(run, job, limits, planning.Token);
                return await SendAsync(run, job, limits, ct, stop);
            }
            catch (PlanOutdated)
            {
                await client.CancelAsync(server.Id, new CancelRunRequest(false, null), ct);
                await EndAsync(run, LocalRunPhase.Failed, "plan_outdated", ct);
            }
            catch (ProtocolException e) when (e.Code is ProtocolErrorCodes.RunNotActive or ProtocolErrorCodes.RunNotFound
                or ProtocolErrorCodes.JobNotFound || e.Status == HttpStatusCode.Gone)
            {
                var ended = e.Code is ProtocolErrorCodes.RunNotFound or ProtocolErrorCodes.JobNotFound
                    ? null
                    : await client.GetRunAsync(server.Id, ct);
                await EndAsync(
                    run,
                    ended?.State == RunState.Cancelled ? LocalRunPhase.Cancelled : LocalRunPhase.Failed,
                    ended?.EndReason ?? e.Code,
                    ct);
                return new PlanningResult(PlanningStatus.RunEnded, run.Id, e.Code);
            }
        }

        // The disk or the server changed under every attempt: the next poll starts over.
        return new PlanningResult(PlanningStatus.RunEnded);
    }

    /// <summary>The local run that goes with the server's one, or null when the server's one had to be given up.</summary>
    private async Task<LocalRun?> ResumeAsync(AgentJob job, RunDto server, RunTrigger trigger, CancellationToken ct)
    {
        LocalRun? mine = null;
        foreach (var run in (await state.GetUnfinishedRunsAsync(ct)).Where(r => r.JobId == job.Id))
        {
            if (run.ServerRunId == server.Id)
                mine = run;
            else
                await EndAsync(run, LocalRunPhase.Failed, "superseded", ct);
        }

        if (mine is { Phase: not LocalRunPhase.Scanning })
            return mine;
        if (mine is not null)
        {
            // Cut while its plan was being saved: what was saved of it is not trusted.
            await EndAsync(mine, LocalRunPhase.Failed, "interrupted", ct);
        }
        else if (server.State == RunState.Uploading)
        {
            var uploading = NewRun(job, server, trigger, LocalRunPhase.Uploading);
            await state.SaveRunAsync(uploading, ct);
            return uploading;
        }

        // The agent works with an older Job: its sources and destination may not be the ones of the run.
        if (server.JobRevision > job.Revision)
            throw new JobOutdatedException(job.Id);
        if (server.JobRevision < job.Revision)
        {
            await client.CancelAsync(server.Id, new CancelRunRequest(false, null), ct);
            return null;
        }

        // A plan the server already holds in part cannot be rebuilt: the totals of the close would not match.
        if (server.AcceptedBatches > 0)
        {
            // What the run got is unknown here: whatever was left of a plan is scanned again.
            await state.ReplacePendingPlanAsync(job.Id, [], ct);
            await client.CancelAsync(server.Id, new CancelRunRequest(false, null), ct);
            return null;
        }

        // What was left of a plan made for another revision of the job no longer holds.
        if (await state.GetLatestRunAsync(job.Id, ct) is { } latest && latest.JobRevision != server.JobRevision)
            await state.ReplacePendingPlanAsync(job.Id, [], ct);

        var created = NewRun(job, server, trigger, LocalRunPhase.Scanning);
        await state.SaveRunAsync(created, ct);
        return created;
    }

    private LocalRun NewRun(AgentJob job, RunDto server, RunTrigger trigger, LocalRunPhase phase) => new(
        Guid.NewGuid(), job.Id, server.JobRevision, server.Id, trigger, LocalRunKind.Normal, phase, Guid.NewGuid(), time.GetUtcNow(), null, null, null);

    private async Task EndAsync(LocalRun run, LocalRunPhase phase, string? reason, CancellationToken ct)
    {
        // A plan that never closed did not reach the server whole: its rest is not something to continue with.
        if (run.Phase is not (LocalRunPhase.Uploading or LocalRunPhase.Completing))
            await state.ReplacePendingPlanAsync(run.JobId, [], ct);
        await state.SaveRunAsync(run with { Phase = phase, FinishedAt = time.GetUtcNow(), EndReason = reason }, ct);
    }

    /// <summary>Saves the plan of the run: what was left of the previous one, or else a new scan of every source.</summary>
    private async Task<LocalRun> PlanAsync(LocalRun run, AgentJob job, ProtocolLimits limits, CancellationToken ct)
    {
        var pending = await state.GetPendingPlanAsync(job.Id, ct);
        var continuation = pending.Count > 0;
        var full = false;
        if (!continuation)
            (pending, full) = await ScanAsync(run, job, limits, ct);

        var kind = continuation ? LocalRunKind.Continuation : full ? LocalRunKind.FullVerify : LocalRunKind.Normal;
        var fileCount = pending.Count(e => e.Kind == PlanEntryKind.File);

        // Too large for one run: files up to the limit now; deletions wait until there is no file left (agente-pc.md 4.8).
        var now = pending.Count <= limits.PlanMaxEntries
            ? pending
            : [.. pending.Where(e => fileCount == 0 || e.Kind == PlanEntryKind.File).Take(limits.PlanMaxEntries)];
        var taken = now.Select(e => e.Seq).ToHashSet();

        await state.SaveRunEntriesAsync(
            [.. now.Select((e, i) => new LocalRunEntry(
                run.Id, i, e.SourceName, e.RelativePath, e.Kind, e.Size, e.MTimeUtc, e.Sha256, null, null, null, null, 0))],
            ct);
        await state.ReplacePendingPlanAsync(job.Id, [.. pending.Where(e => !taken.Contains(e.Seq))], ct);
        run = run with { Kind = kind, Phase = LocalRunPhase.Planning };
        await state.SaveRunAsync(run, ct);

        // Only now is what the scan found kept: until here the folders stay dirty.
        if (!continuation)
        {
            foreach (var (ticket, result) in _watched)
                watches!.Commit(ticket, result);
        }

        return run;
    }

    private async Task<(IReadOnlyList<PendingPlanEntry> Plan, bool Full)> ScanAsync(
        LocalRun run, AgentJob job, ProtocolLimits limits, CancellationToken ct)
    {
        var stored = (await state.GetSourceStatesAsync(ct)).Where(s => s.JobId == job.Id).ToList();
        var changes = SourcePlanner.Plan(job.Sources, stored, files.Rules);
        foreach (var (from, to) in changes.Renamed)
        {
            await state.RenameSourceAsync(job.Id, from, to, ct);
        }

        foreach (var name in changes.Removed)
        {
            await state.RemoveSourceAsync(job.Id, name, ct);
            await state.RemoveStatusNoteAsync(SafeSourceScanner.NoteKey(job.Id, name), ct);
        }

        var generationText = await state.GetConfigAsync(AgentConfigKeys.IndexGeneration, ct);
        var generation = int.TryParse(generationText, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        var plan = new List<PendingPlanEntry>();
        var deletions = new List<PendingPlanEntry>();
        var issues = new List<LocalRunIssue>();
        var anyFull = false;
        _watched.Clear();

        for (var position = 0; position < job.Sources.Count; position++)
        {
            var source = job.Sources[position];
            var previous = await state.GetSourceStateAsync(job.Id, source.Name, ct);
            var full = previous is null
                || previous.FullVerifyRequired
                || !(ScheduleEvaluator.NextReconciliation(
                    previous.LastFullVerifyAt, time.GetUtcNow(), _options.FullVerifyInterval, _options.ClockSkewTolerance) > time.GetUtcNow())
                || previous.DeviceRootNodeId != job.DeviceRootNodeId;
            anyFull |= full;
            var index = await state.GetIndexEntriesAsync(job.Id, source.Name, ct);
            var request = new SourceScanRequest(
                job.Id, position, source.Name, source.ClientPath, job.DeviceRootNodeId, job.DeleteMode,
                source.Filters ?? job.Filters,
                new ScanLimits(limits.MaxFileBytes, limits.PathMaxChars, limits.PathMaxSegments),
                generation, previous, index);
            var ticket = watches?.Begin(request, full);
            var result = await _scanner.ScanAsync(request with { Partial = ticket?.Partial }, ct);
            if (ticket is not null)
                _watched.Add((ticket, result));

            // Forgotten paths go before the state that stops remembering them as forgotten.
            await state.RemoveIndexEntriesAsync(job.Id, source.Name, result.ForgottenPaths, ct);
            await state.SaveSourceStateAsync(result.State with { FullVerifyRequired = full }, ct);
            if (result.Note is { } note)
                await state.SaveStatusNoteAsync(note, ct);
            else
                await state.RemoveStatusNoteAsync(SafeSourceScanner.NoteKey(job.Id, source.Name), ct);
            issues.AddRange(result.Issues.Select(i => new LocalRunIssue(run.Id, issues.Count, source.Name, i.RelativePath, i.Code)));

            var entries = result.Candidates
                .Select(c => (c.RelativePath, c.Size, c.MTimeUtc, c.Sha256))
                .ToList();
            foreach (var candidate in result.Candidates)
            {
                if (candidate.FileIdentity is { } identity)
                    _identities[(source.Name, candidate.RelativePath)] = identity;
            }

            if (full)
            {
                // The unchanged files go too, with the hash of the index: nothing is read again.
                var skip = new HashSet<string>(result.ForgottenPaths, StringComparer.Ordinal);
                skip.UnionWith(entries.Select(e => e.RelativePath));
                skip.UnionWith(result.Issues.Where(i => i.RelativePath is not null).Select(i => i.RelativePath!));
                var seen = result.SeenPaths.ToHashSet(StringComparer.Ordinal);
                entries.AddRange(index
                    .Where(e => e.State == IndexEntryState.Confirmed && seen.Contains(e.RelativePath) && !skip.Contains(e.RelativePath))
                    .Select(e => (e.RelativePath, e.Size, e.MTimeUtc, e.Sha256)));
            }

            plan.AddRange(entries.OrderBy(e => e.RelativePath, StringComparer.Ordinal).Select(e => new PendingPlanEntry(
                job.Id, 0, source.Name, e.RelativePath, PlanEntryKind.File, e.Size, e.MTimeUtc, e.Sha256)));
            deletions.AddRange(result.DeletionCandidates.OrderBy(e => e.RelativePath, StringComparer.Ordinal).Select(e => new PendingPlanEntry(
                job.Id, 0, source.Name, e.RelativePath, PlanEntryKind.Deletion, null, null, null)));
        }

        await state.AddRunIssuesAsync(issues, ct);
        return ([.. plan.Concat(deletions).Select((e, i) => e with { Seq = i })], anyFull);
    }

    /// <summary>Sends the batches not yet accepted and closes the plan.</summary>
    private async Task<PlanningResult> SendAsync(LocalRun run, AgentJob job, ProtocolLimits limits, CancellationToken ct, CancellationToken stop)
    {
        var renewedId = false;
        var closeAttempts = 0;
        var wait = TimeSpan.FromSeconds(1);
        while (true)
        {
            try
            {
                if (run.Phase == LocalRunPhase.Planning)
                {
                    await SendBatchesAsync(run, job, limits, ct, stop);
                    run = run with { Phase = LocalRunPhase.Closing };
                    await state.SaveRunAsync(run, ct);
                }

                var batches = await state.GetRunBatchesAsync(run.Id, ct);
                var outcome = await client.ClosePlanAsync(
                    run.ServerRunId!.Value,
                    new ClosePlanRequest(batches.Count, batches.Sum(b => b.EntryCount), batches.Sum(b => b.DeletionCount)),
                    ct);
                switch (outcome)
                {
                    case ClosePlanOutcome.Uploading:
                        await ConfirmAsync(run, job, ct);
                        return new PlanningResult(PlanningStatus.ReadyToUpload, run.Id);

                    case ClosePlanOutcome.Linking:
                        await Task.Delay(wait, time, ct);
                        wait = TimeSpan.FromSeconds(Math.Min(wait.TotalSeconds + 1, 5));
                        break;

                    case ClosePlanOutcome.Incomplete when ++closeAttempts < MaxCloseAttempts:
                        foreach (var batch in batches)
                            await state.SaveRunBatchAsync(batch with { State = LocalRunBatchState.Pending }, ct);
                        run = run with { Phase = LocalRunPhase.Planning };
                        await state.SaveRunAsync(run, ct);
                        break;

                    case ClosePlanOutcome.Incomplete:
                        throw new PlanOutdated();

                    case ClosePlanOutcome.QuotaExceeded quota:
                        await state.SaveStatusNoteAsync(
                            new StatusNote(
                                QuotaNote + job.Id,
                                StatusSeverity.Error,
                                JsonSerializer.Serialize(
                                    new { code = ProtocolErrorCodes.QuotaExceeded, missingBytes = quota.Scopes.Max(s => s.MissingBytes) },
                                    ProtocolJson.Options),
                                time.GetUtcNow()),
                            ct);
                        await state.ReplacePendingPlanAsync(job.Id, [], ct);
                        await EndAsync(run, LocalRunPhase.Failed, ProtocolErrorCodes.QuotaExceeded, ct);
                        return new PlanningResult(PlanningStatus.QuotaExceeded, run.Id, ProtocolErrorCodes.QuotaExceeded);
                }
            }
            catch (ProtocolException e) when (e.Code == ProtocolErrorCodes.BatchIdReused && !renewedId)
            {
                renewedId = true;
                log?.Invoke($"batch_id_reused in run {run.ServerRunId}: agent error, the batch is sent with another id.");
                var rejected = (await state.GetRunBatchesAsync(run.Id, ct)).First(b => b.State == LocalRunBatchState.Pending);
                await state.SaveRunBatchAsync(rejected with { BatchId = Guid.NewGuid() }, ct);
            }
            catch (ProtocolException e) when (e.Code == ProtocolErrorCodes.PlanClosed && run.Phase == LocalRunPhase.Planning)
            {
                run = run with { Phase = LocalRunPhase.Closing };
                await state.SaveRunAsync(run, ct);
            }
        }
    }

    private async Task SendBatchesAsync(LocalRun run, AgentJob job, ProtocolLimits limits, CancellationToken ct,
        CancellationToken stop)
    {
        var entries = (await state.GetRunEntriesAsync(run.Id, ct)).OrderBy(e => e.Seq).ToList();
        var batches = (await state.GetRunBatchesAsync(run.Id, ct)).OrderBy(b => b.Seq).ToList();
        var next = 0;
        foreach (var saved in batches)
        {
            var batch = saved;
            var content = new List<LocalRunEntry>();
            while (content.Count < batch.EntryCount + batch.DeletionCount)
            {
                var entry = entries[next++];
                if (entry.Result != WithdrawnResult)
                    content.Add(entry);
            }

            if (batch.State == LocalRunBatchState.Pending)
            {
                stop.ThrowIfCancellationRequested();
                // A resend carries the same content, so a deletion that stopped being true cannot just be left out.
                if ((await GoneAsync(job, content, ct)).Count != batch.DeletionCount)
                    throw new PlanOutdated();
                await SendBatchAsync(run, batch, content, ct);
            }
        }

        var maxEntries = Math.Clamp(limits.BatchMaxEntries, 1, MaxBatchEntries);
        var sequence = batches.Count;
        while (next < entries.Count)
        {
            var content = new List<LocalRunEntry>();

            // The envelope: batch id, the two arrays and their names.
            var bytes = 128;
            while (next < entries.Count && content.Count < maxEntries)
            {
                var entry = entries[next];
                if (entry.Result != WithdrawnResult)
                {
                    var size = JsonSerializer.SerializeToUtf8Bytes(Wire(entry), Wire(entry).GetType(), ProtocolJson.Options).Length + 1;
                    if (content.Count > 0 && bytes + size > limits.BatchMaxBytes)
                        break;
                    bytes += size;
                    content.Add(entry);
                }

                next++;
            }

            var gone = await GoneAsync(job, content, ct);
            var withdrawn = content.Where(e => e.Kind == PlanEntryKind.Deletion && !gone.Contains((e.SourceName, e.RelativePath))).ToList();
            if (withdrawn.Count > 0)
            {
                await state.SaveRunEntriesAsync([.. withdrawn.Select(e => e with { Result = WithdrawnResult })], ct);
                content = [.. content.Except(withdrawn)];
            }

            if (content.Count == 0)
                continue;

            var files = content.Count(e => e.Kind == PlanEntryKind.File);
            var batch = new LocalRunBatch(run.Id, sequence++, Guid.NewGuid(), files, content.Count - files, LocalRunBatchState.Pending);
            await state.SaveRunBatchAsync(batch, ct);
            await SendBatchAsync(run, batch, content, ct);
        }
    }

    private static object Wire(LocalRunEntry e) => e.Kind == PlanEntryKind.File
        ? new ManifestFileEntry(
            e.SourceName, e.RelativePath, e.Size!.Value,
            e.MTimeUtc!.Value.UtcDateTime.ToString(MtimeFormat, CultureInfo.InvariantCulture),
            ContentHash.Prefix + e.Sha256)
        : new ManifestDeletionEntry(e.SourceName, e.RelativePath);

    /// <summary>The deletions of a batch that are still true, checked on disk just before sending them.</summary>
    private async Task<HashSet<(string, string)>> GoneAsync(AgentJob job, List<LocalRunEntry> content, CancellationToken ct)
    {
        var gone = new HashSet<(string, string)>();
        foreach (var group in content.Where(e => e.Kind == PlanEntryKind.Deletion).GroupBy(e => e.SourceName))
        {
            var source = await state.GetSourceStateAsync(job.Id, group.Key, ct);
            if (source is null)
                continue;
            var candidates = new List<IndexEntry>();
            foreach (var entry in group)
            {
                if (await state.GetIndexEntryAsync(job.Id, group.Key, entry.RelativePath, ct) is { } known)
                    candidates.Add(known);
            }

            foreach (var entry in await _verifier.VerifyAsync(new LocalPath(source.ClientPath), source, candidates, ct))
                gone.Add((group.Key, entry.RelativePath));
        }

        return gone;
    }

    private async Task SendBatchAsync(LocalRun run, LocalRunBatch batch, List<LocalRunEntry> content, CancellationToken ct)
    {
        var fileEntries = content.Where(e => e.Kind == PlanEntryKind.File).ToList();
        var deletionEntries = content.Where(e => e.Kind == PlanEntryKind.Deletion).ToList();
        var response = await client.SubmitBatchAsync(
            run.ServerRunId!.Value,
            new ManifestBatchRequest(
                batch.BatchId,
                [.. fileEntries.Select(e => (ManifestFileEntry)Wire(e))],
                [.. deletionEntries.Select(e => (ManifestDeletionEntry)Wire(e))]),
            ct);

        var results = new List<LocalRunEntry>();
        var index = new List<IndexEntry>();
        foreach (var answer in response.Entries)
        {
            var entry = fileEntries[answer.Index];
            results.Add(entry with { Result = answer.Result, EntryId = answer.EntryId, UploadId = answer.UploadId });
            var known = await state.GetIndexEntryAsync(run.JobId, entry.SourceName, entry.RelativePath, ct);
            if (answer.Result is not (FileEntryResults.Unchanged or FileEntryResults.Link))
            {
                // The server does not have what the index took for confirmed: it stays a candidate until it does.
                if (known is { State: IndexEntryState.Confirmed })
                    index.Add(known with { State = IndexEntryState.Pending, LastResult = answer.Result, ConfirmedAt = null });
                continue;
            }

            var confirmed = answer.Result == FileEntryResults.Unchanged;
            index.Add(new IndexEntry(
                run.JobId, entry.SourceName, entry.RelativePath, entry.Size!.Value, entry.MTimeUtc!.Value, entry.Sha256!,
                _identities.TryGetValue((entry.SourceName, entry.RelativePath), out var identity) ? identity : known?.FileIdentity,
                confirmed ? IndexEntryState.Confirmed : IndexEntryState.Pending,
                confirmed ? answer.Result : LinkResult,
                run.ScanId,
                confirmed ? time.GetUtcNow() : null));
        }

        results.AddRange(response.Deletions.Select(a => deletionEntries[a.Index] with { Result = a.Result, EntryId = a.EntryId }));
        await state.SaveEntryResultsAsync(results, index, ct);
        // The server holds a file under that name: the index forgets the entry, which must never be deleted again.
        foreach (var group in results
            .Where(e => e.Kind == PlanEntryKind.Deletion && e.Result == DeletionEntryResults.IgnoredConflictsWithFile)
            .GroupBy(e => e.SourceName))
        {
            await state.RemoveIndexEntriesAsync(run.JobId, group.Key, [.. group.Select(e => e.RelativePath)], ct);
        }

        await state.SaveRunBatchAsync(batch with { State = LocalRunBatchState.Accepted }, ct);
    }

    /// <summary>
    /// The entries of the run, once the links the close turned into uploads are saved as such. The list is asked for
    /// whatever the close counted: a close repeated after a cut may not count them again.
    /// </summary>
    private async Task<IReadOnlyList<LocalRunEntry>> SettleLinksAsync(LocalRun run, CancellationToken ct)
    {
        var entries = await state.GetRunEntriesAsync(run.Id, ct);
        if (entries.All(e => e.Result != FileEntryResults.Link))
            return entries;

        var uploads = new Dictionary<Guid, string>();
        await foreach (var upload in client.ListPendingUploadsAsync(run.ServerRunId!.Value, ct))
            uploads[upload.EntryId] = upload.UploadId;

        var converted = entries
            .Where(e => e.Result == FileEntryResults.Link && e.EntryId is { } id && uploads.ContainsKey(id))
            .Select(e => e with { Result = FileEntryResults.Upload, UploadId = uploads[e.EntryId!.Value] })
            .ToList();
        if (converted.Count == 0)
            return entries;

        await state.SaveRunEntriesAsync(converted, ct);
        return await state.GetRunEntriesAsync(run.Id, ct);
    }

    /// <summary>
    /// What only the close answered with 200 confirms: deletions and the reconciliation. A link may still fail there
    /// (ClosePlan.cs), so it stays pending until the report of the run is read (<see cref="RunExecutor"/>).
    /// </summary>
    private async Task ConfirmAsync(LocalRun run, AgentJob job, CancellationToken ct)
    {
        var index = new List<IndexEntry>();
        foreach (var entry in await SettleLinksAsync(run, ct))
        {
            if (entry.Kind != PlanEntryKind.Deletion || entry.Result != DeletionEntryResults.Accepted)
                continue;
            if (await state.GetIndexEntryAsync(job.Id, entry.SourceName, entry.RelativePath, ct) is { } known)
                index.Add(known with { State = IndexEntryState.DeletionReported, LastResult = entry.Result });
        }

        await state.SaveIndexEntriesAsync(index, ct);

        if ((await state.GetPendingPlanAsync(job.Id, ct)).Count > 0)
        {
            // A continuation that got nothing accepted would be followed by the same one for ever.
            var accepted = (await state.GetRunEntriesAsync(run.Id, ct))
                .Any(e => e.Result is not null && e.Result != FileEntryResults.Error && e.Result != WithdrawnResult);
            if (run.Kind == LocalRunKind.Continuation && !accepted)
                await state.ReplacePendingPlanAsync(job.Id, [], ct);
        }
        else
        {
            foreach (var source in (await state.GetSourceStatesAsync(ct)).Where(s => s.JobId == job.Id))
            {
                if (source is { FullVerifyRequired: true, LastProbe: SourceProbeState.Ok or SourceProbeState.Changed })
                    await state.SaveSourceStateAsync(source with { LastFullVerifyAt = time.GetUtcNow(), FullVerifyRequired = false }, ct);
            }
        }

        await state.RemoveStatusNoteAsync(QuotaNote + job.Id, ct);
        await state.SaveRunAsync(run with { Phase = LocalRunPhase.Uploading }, ct);
    }
}
