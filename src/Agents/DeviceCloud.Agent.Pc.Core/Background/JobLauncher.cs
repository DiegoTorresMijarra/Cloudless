using System.Collections.Concurrent;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>How a launch of a job ended, for whoever asked for it. Not reported when it is going to be tried again.</summary>
internal sealed record JobResult(Guid JobId, RunStatus Status, string? Code, DateTimeOffset StartedAt, Guid? LocalRunId);

/// <summary>What the scheduler launches: the run engine, with the orderly stop and the note of a refusal.</summary>
internal sealed class JobLauncher(
    IBackupProtocolClient client,
    RunExecutor executor,
    IAgentStateStore state,
    TimeProvider time,
    Func<Guid, CancellationToken, Task> settle,
    Func<JobResult, Task> ended,
    CancellationToken hard,
    CancellationToken stop) : IRunLauncher
{
    private sealed record Running(CancellationTokenSource Stop, DateTimeOffset StartedAt);

    private readonly ConcurrentDictionary<Guid, Running> _running = new();

    /// <summary>When the run of a job in progress was started; null when none is.</summary>
    public DateTimeOffset? StartedAt(Guid jobId) => _running.TryGetValue(jobId, out var run) ? run.StartedAt : null;

    /// <summary>Stops the run of a job at its next safe point.</summary>
    public void Cancel(Guid jobId)
    {
        if (_running.TryGetValue(jobId, out var run))
            run.Stop.Cancel();
    }

    public async Task<Scheduling.RunOutcome> RunAsync(DueRun due, CancellationToken cancellationToken)
    {
        var jobId = due.Job.Id;
        // What a cancelled command left open is closed first; while that cannot be done, the launch fails and is tried again.
        await settle(jobId, hard);
        // The run to resume may have been closed by that, or since the pass saw it open: no other one takes its place.
        if (due.Resume is { } open && await state.GetRunAsync(open.Id, hard) is { FinishedAt: not null })
            return new Scheduling.RunOutcome(RunOutcomeKind.Completed);
        var startedAt = due.Resume?.StartedAt ?? time.GetUtcNow();
        using var soft = CancellationTokenSource.CreateLinkedTokenSource(stop);
        _running[jobId] = new Running(soft, startedAt);
        try
        {
            var limits = (await client.GetProtocolAsync(hard)).Limits;
            var outcome = await executor.RunAsync(due.Job, limits, due.Trigger, hard, soft.Token);
            if (outcome.LocalRunId is { } localId && await state.GetRunAsync(localId, hard) is { } local)
                startedAt = local.StartedAt;
            var result = new JobResult(jobId, outcome.Status, outcome.Code, startedAt, outcome.LocalRunId);
            var key = $"runRejected:{jobId}";
            if (outcome.Status == RunStatus.Rejected)
            {
                var note = JsonSerializer.Serialize(new { jobId, job = due.Job.Name, code = outcome.Code }, ProtocolJson.Options);
                await state.SaveStatusNoteAsync(new StatusNote(key, StatusSeverity.Warning, note, time.GetUtcNow()), hard);
                await ended(result);
                return new Scheduling.RunOutcome(RunOutcomeKind.Deferred, outcome.RetryAfter);
            }

            await state.RemoveStatusNoteAsync(key, hard);
            await ended(result);
            return new Scheduling.RunOutcome(RunOutcomeKind.Completed);
        }
        catch (OperationCanceledException) when (soft.IsCancellationRequested || hard.IsCancellationRequested)
        {
            return new Scheduling.RunOutcome(RunOutcomeKind.Deferred);
        }
        finally
        {
            _running.TryRemove(jobId, out _);
        }
    }
}
