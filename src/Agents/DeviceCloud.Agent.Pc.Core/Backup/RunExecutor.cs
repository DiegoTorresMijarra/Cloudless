using System.Net;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

public enum RunStatus
{
    /// <summary>The run, and the continuations it needed, are completed; see the report for its issues.</summary>
    Completed,

    QuotaExceeded,

    Rejected,

    /// <summary>The server ended the run (cancelled, abandoned...); it is not retried.</summary>
    RunEnded,

    /// <summary>The agent could not go on and gave the run up.</summary>
    Failed,
}

public sealed record RunOutcome(
    RunStatus Status, Guid? LocalRunId = null, string? Code = null, TimeSpan? RetryAfter = null, RunReport? Report = null);

/// <summary>
/// Runs one job from start to end: plan, uploads, completion and continuations (agente-pc.md 4.9 to 4.11). Calling
/// <see cref="RunAsync"/> again after any cut carries on with the run where it was. A network failure or a retryable
/// answer propagates to the caller and leaves the run as it is.
/// </summary>
public sealed class RunExecutor(
    IBackupProtocolClient client,
    ITusUploader tus,
    IAgentStateStore state,
    IFileSystem files,
    IProcessEnvironment environment,
    IDeviceConditions conditions,
    BandwidthLimiter limiter,
    TimeProvider time,
    RunOptions? options = null,
    Action<string>? log = null,
    SourceWatches? watches = null)
{
    private const string MaxDuration = "max_duration";
    private const string ClientIssuePrefix = "client_";
    private const int MaxClientIssues = 1000;

    // RunIssueListMax of the server, fixed: the report does not say whether it was truncated.
    private const int MaxReportIssues = 1000;

    // Only a bound: each continuation takes a part of what was pending, or drops it.
    private const int MaxRounds = 1000;

    private readonly RunOptions _options = options ?? new();
    private readonly RunCoordinator _coordinator = new(client, state, files, environment, time, options, log, watches);

    public async Task<RunOutcome> RunAsync(AgentJob job, ProtocolLimits limits, RunTrigger trigger, CancellationToken ct,
        CancellationToken stop = default)
    {
        var restarted = false;
        var outcome = new RunOutcome(RunStatus.RunEnded);
        for (var round = 0; round < MaxRounds; round++)
        {
            // A run whose completion was asked for is asked again before anything: opening would give another run.
            var run = (await state.GetUnfinishedRunsAsync(ct))
                .FirstOrDefault(r => r.JobId == job.Id && r is { Phase: LocalRunPhase.Completing, ServerRunId: not null });
            if (run is null)
            {
                var plan = await _coordinator.RunAsync(job, limits, trigger, ct, stop);
                if (plan.Status != PlanningStatus.ReadyToUpload)
                {
                    var status = plan.Status switch
                    {
                        PlanningStatus.QuotaExceeded => RunStatus.QuotaExceeded,
                        PlanningStatus.Rejected => RunStatus.Rejected,
                        _ => RunStatus.RunEnded,
                    };
                    return new RunOutcome(status, plan.LocalRunId, plan.Code, plan.RetryAfter);
                }

                run = (await state.GetRunAsync(plan.LocalRunId!.Value, ct))!;
            }

            try
            {
                if (run.Phase != LocalRunPhase.Completing)
                {
                    using var gate = new TransferGate(limiter, conditions, state, time, _options.ConditionRecheckInterval, job, run.Trigger);
                    await new RunUploader(client, tus, state, files, gate, time, _options, log, stop).UploadAsync(run, job, limits, ct);
                }

                outcome = await CompleteAsync(run, job, ct);
            }
            catch (ProtocolException e) when (RunUploader.MayHaveEnded(e))
            {
                var (ended, reason) = await EndedByServerAsync(run, e, ct);

                // Too long a run is split: what is left goes in a new one (agente-pc.md 4.11).
                if (reason == MaxDuration && !restarted)
                {
                    restarted = true;
                    continue;
                }

                return ended;
            }
            catch (Exception e) when (e is not (ProtocolException or HttpRequestException or IOException
                or UnauthorizedAccessException or OperationCanceledException))
            {
                log?.Invoke($"Run {run.ServerRunId} failed: {e}");
                return await GiveUpAsync(run, e, ct);
            }

            if ((await state.GetPendingPlanAsync(job.Id, ct)).Count == 0)
                return outcome;
        }

        return outcome;
    }

    private async Task<RunOutcome> CompleteAsync(LocalRun run, AgentJob job, CancellationToken ct)
    {
        run = run with { Phase = LocalRunPhase.Completing };
        await state.SaveRunAsync(run, ct);

        var issues = (await state.GetRunIssuesAsync(run.Id, ct))
            .Where(i => i.Code.StartsWith(ClientIssuePrefix, StringComparison.Ordinal))
            .OrderBy(i => i.Seq)
            .Take(MaxClientIssues)
            .Select(i => new ClientIssue(i.SourceName, i.RelativePath ?? "", i.Code))
            .ToList();
        var report = await client.CompleteAsync(run.ServerRunId!.Value, new CompleteRunRequest(issues), ct);

        // Before the run is ended: cut here, the run is completed again and answers the same report.
        await ConfirmLinksAsync(run, report, ct);

        foreach (var source in job.Sources)
        {
            var reported = (await state.GetIndexEntriesAsync(job.Id, source.Name, ct))
                .Where(e => e.State == IndexEntryState.DeletionReported)
                .Select(e => e.RelativePath)
                .ToList();
            await state.RemoveIndexEntriesAsync(job.Id, source.Name, reported, ct);
        }

        await EndAsync(run, LocalRunPhase.Done, null, ct);
        return new RunOutcome(RunStatus.Completed, run.Id, Report: report);
    }

    /// <summary>
    /// Confirms the links the report does not name. A report with as many issues as it can hold may be truncated, and
    /// then none is confirmed: they are sent again by the next run.
    /// </summary>
    private async Task ConfirmLinksAsync(LocalRun run, RunReport report, CancellationToken ct)
    {
        if (report.Issues.Count >= MaxReportIssues)
            return;

        // A file left out by a name collision shares its key with the one that was copied, and says nothing about it.
        var failed = report.Issues.Where(i => i.Code != ClientIssueCodes.NameConflict)
            .Select(i => ServerName.KeyOf(i.Path)).ToHashSet(StringComparer.Ordinal);
        var index = new List<IndexEntry>();
        foreach (var entry in await state.GetRunEntriesAsync(run.Id, ct))
        {
            if (entry.Result != FileEntryResults.Link || failed.Contains(ServerName.KeyOf($"{entry.SourceName}/{entry.RelativePath}")))
                continue;
            var known = await state.GetIndexEntryAsync(run.JobId, entry.SourceName, entry.RelativePath, ct);
            if (known is { State: IndexEntryState.Pending, LastResult: RunCoordinator.LinkResult }
                && known.Sha256 == entry.Sha256)
            {
                index.Add(known with
                {
                    State = IndexEntryState.Confirmed,
                    LastResult = entry.Result,
                    ConfirmedAt = time.GetUtcNow(),
                });
            }
        }

        await state.SaveIndexEntriesAsync(index, ct);
    }

    /// <summary>Closes the local run the way the server says it ended.</summary>
    private async Task<(RunOutcome Outcome, string? Reason)> EndedByServerAsync(LocalRun run, ProtocolException e, CancellationToken ct)
    {
        RunDto? server = null;
        if (e.Code is not (ProtocolErrorCodes.RunNotFound or ProtocolErrorCodes.JobNotFound))
            server = await client.GetRunAsync(run.ServerRunId!.Value, ct);

        // The run is alive: the answer was about something else, and the caller tries again.
        if (server?.State is RunState.Planning or RunState.Uploading)
            throw e;

        var phase = server?.State switch
        {
            RunState.Cancelled => LocalRunPhase.Cancelled,
            RunState.Completed or RunState.CompletedWithErrors => LocalRunPhase.Done,
            RunState.Abandoned when server.EndReason == MaxDuration => LocalRunPhase.Done,
            _ => LocalRunPhase.Failed,
        };
        var reason = server?.EndReason ?? e.Code;
        await EndAsync(run, phase, reason, ct);
        return (new RunOutcome(RunStatus.RunEnded, run.Id, e.Code), reason);
    }

    private async Task<RunOutcome> GiveUpAsync(LocalRun run, Exception failure, CancellationToken ct)
    {
        var reason = failure.GetType().Name;
        try
        {
            await client.CancelAsync(run.ServerRunId!.Value, new CancelRunRequest(true, reason), ct);
        }
        catch (Exception e) when (e is ProtocolException or HttpRequestException or IOException)
        {
            // The server abandons a run that stops moving.
            log?.Invoke($"Run {run.ServerRunId} could not be cancelled: {e.Message}");
        }

        await EndAsync(run, LocalRunPhase.Failed, reason, ct);
        return new RunOutcome(RunStatus.Failed, run.Id);
    }

    private Task EndAsync(LocalRun run, LocalRunPhase phase, string? reason, CancellationToken ct) =>
        state.SaveRunAsync(run with { Phase = phase, FinishedAt = time.GetUtcNow(), EndReason = reason }, ct);
}
