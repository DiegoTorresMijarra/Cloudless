using System.Collections.Concurrent;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>How a launch of a job ended, for whoever asked for it. Not reported when it is going to be tried again.</summary>
internal sealed record JobResult(Guid JobId, RunStatus Status, string? Code);

/// <summary>What the scheduler launches: the run engine, with the orderly stop and the note of a refusal.</summary>
internal sealed class JobLauncher(
    IBackupProtocolClient client,
    RunExecutor executor,
    IAgentStateStore state,
    TimeProvider time,
    Func<JobResult, Task> ended,
    CancellationToken hard,
    CancellationToken stop) : IRunLauncher
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _running = new();

    /// <summary>Stops the run of a job at its next safe point.</summary>
    public void Cancel(Guid jobId)
    {
        if (_running.TryGetValue(jobId, out var run))
            run.Cancel();
    }

    public async Task<Scheduling.RunOutcome> RunAsync(DueRun due, CancellationToken cancellationToken)
    {
        var jobId = due.Job.Id;
        using var soft = CancellationTokenSource.CreateLinkedTokenSource(stop);
        _running[jobId] = soft;
        try
        {
            var limits = (await client.GetProtocolAsync(hard)).Limits;
            var outcome = await executor.RunAsync(due.Job, limits, due.Trigger, hard, soft.Token);
            var key = $"runRejected:{jobId}";
            if (outcome.Status == RunStatus.Rejected)
            {
                var note = JsonSerializer.Serialize(new { jobId, job = due.Job.Name, code = outcome.Code }, ProtocolJson.Options);
                await state.SaveStatusNoteAsync(new StatusNote(key, StatusSeverity.Warning, note, time.GetUtcNow()), hard);
                await ended(new JobResult(jobId, outcome.Status, outcome.Code));
                return new Scheduling.RunOutcome(RunOutcomeKind.Deferred, outcome.RetryAfter);
            }

            await state.RemoveStatusNoteAsync(key, hard);
            await ended(new JobResult(jobId, outcome.Status, outcome.Code));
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
