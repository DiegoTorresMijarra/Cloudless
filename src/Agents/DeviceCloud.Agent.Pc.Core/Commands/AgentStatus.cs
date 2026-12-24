using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Commands;

public sealed record RunStatusInfo(DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Phase, string? EndReason);

/// <summary>Probe is what the last look at the source found; null when it was never looked at.</summary>
public sealed record SourceStatusInfo(string Name, string Path, string? Probe, DateTimeOffset? LastScanAt, DateTimeOffset? NextReconciliation);

public sealed record JobStatusInfo(
    Guid Id, string Name, bool Enabled, string Schedule, DateTimeOffset? NextRun, RunStatusInfo? LastRun,
    IReadOnlyList<SourceStatusInfo> Sources);

/// <summary>What the local state says about the Jobs (agente-pc.md 8).</summary>
public static class AgentStatus
{
    public static async Task<IReadOnlyList<JobStatusInfo>> JobsAsync(
        IAgentStateStore state, SchedulerOptions options, DateTimeOffset now, CancellationToken ct)
    {
        var evaluator = new ScheduleEvaluator(options);
        var sources = await state.GetSourceStatesAsync(ct);
        var jobs = new List<JobStatusInfo>();
        foreach (var copy in await state.GetJobCopiesAsync(ct))
        {
            try
            {
                jobs.Add(await JobAsync(state, evaluator, sources, copy, options, now, ct));
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // The others are still shown.
                jobs.Add(new JobStatusInfo(copy.JobId, $"(copia ilegible: {copy.JobId})", copy.Enabled, "", null, null, []));
            }
        }

        return jobs;
    }

    private static async Task<JobStatusInfo> JobAsync(
        IAgentStateStore state, ScheduleEvaluator evaluator, IReadOnlyList<SourceState> sources, JobCopy copy,
        SchedulerOptions options, DateTimeOffset now, CancellationToken ct)
    {
        var job = DueJobQueue.Read(copy);
        var run = await state.GetLatestRunAsync(job.Id, ct);
        var schedule = job.Schedule;
        DateTimeOffset? next = null;
        try
        {
            next = job.Enabled ? evaluator.NextScheduledAt(schedule, run?.StartedAt ?? copy.ReceivedAt) : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidTimeZoneException or System.Security.SecurityException)
        {
            // A schedule that cannot be understood has no next Run.
        }

        return new JobStatusInfo(
            job.Id, job.Name, job.Enabled,
            JsonSerializer.Serialize(schedule, ProtocolJson.Options),
            next,
            run is null ? null : new RunStatusInfo(run.StartedAt, run.FinishedAt, run.Phase.ToString(), run.EndReason),
            [.. job.Sources.Select(source =>
            {
                var known = sources.FirstOrDefault(s => s.JobId == job.Id && s.SourceName == source.Name);
                return new SourceStatusInfo(
                    source.Name, source.ClientPath, known?.LastProbe.ToString(), known?.LastScanAt,
                    ScheduleEvaluator.NextReconciliation(
                        known?.LastFullVerifyAt, now, options.FullVerifyInterval, options.ClockSkewWarning));
            })]);
    }
}
