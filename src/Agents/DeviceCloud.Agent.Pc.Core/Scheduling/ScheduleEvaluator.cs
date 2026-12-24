using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

/// <summary>
/// Whether a Job is due (agente-pc.md 4.12, 5). Everything is compared with the wall clock at the moment of asking, so a suspension or a
/// jump of the clock needs no detection: whatever was missed is one due Run.
/// </summary>
public sealed class ScheduleEvaluator(SchedulerOptions? options = null)
{
    private readonly SchedulerOptions _options = options ?? new();

    public DueRun? Evaluate(AgentJob job, JobHistory history, DateTimeOffset now)
    {
        if (!job.Enabled)
            return null;
        // An open Run is due at once, to be continued; whatever else is due (a request included) waits for it.
        if (history.OpenRun is { } open)
            return new DueRun(job, open.Trigger, open.Kind, open.StartedAt, open);

        var reconcile = ReconciliationDueAt(job, history, now);
        var kind = reconcile <= now ? LocalRunKind.FullVerify : LocalRunKind.Normal;
        if (job.RunRequested)
            return new DueRun(job, RunTrigger.Manual, kind, history.ReceivedAt);

        var scheduled = NextScheduledAt(job.Schedule, history.Anchor);
        // A reconciliation has one attempt of its own; after a failed one it goes with the pauta.
        var alone = kind == LocalRunKind.FullVerify && !(history.LastStartedAt > reconcile) ? reconcile : null;
        var dueAt = (scheduled <= now, alone) switch
        {
            (true, { } own) => own < scheduled ? own : scheduled,
            (true, null) => scheduled,
            (false, var own) => own,
        };
        return dueAt is { } at ? new DueRun(job, RunTrigger.Scheduled, kind, at) : null;
    }

    /// <summary>When the pauta fires next after <paramref name="anchor"/>; null when it cannot be understood.</summary>
    public DateTimeOffset? NextScheduledAt(AgentSchedule schedule, DateTimeOffset anchor)
    {
        if (schedule.Kind == ScheduleKind.Interval)
            return schedule.IntervalMinutes is > 0 and { } minutes ? anchor.AddMinutes(minutes) : null;
        return CronSchedule.TryParse(schedule.Cron) is { } cron && TimeZoneInfo.TryFindSystemTimeZoneById(schedule.TimeZone, out var zone)
            ? cron.NextAfter(anchor, zone)
            : null;
    }

    /// <summary>
    /// When a source reconciled at <paramref name="lastFullVerifyAt"/> is due again, or null when it is due now: it never
    /// was, or the date is ahead of the clock. The scheduler and the coordinator share this rule.
    /// </summary>
    public static DateTimeOffset? NextReconciliation(
        DateTimeOffset? lastFullVerifyAt, DateTimeOffset now, TimeSpan interval, TimeSpan clockSkew) =>
        lastFullVerifyAt is { } last && last <= now + clockSkew ? last + interval : null;

    private DateTimeOffset? ReconciliationDueAt(AgentJob job, JobHistory history, DateTimeOffset now)
    {
        DateTimeOffset? earliest = null;
        for (var position = 0; position < job.Sources.Count; position++)
        {
            var source = job.Sources[position];
            var candidates = history.Sources.Where(s => s.ClientPath == source.ClientPath).ToList();
            // A source without state is new: it has no index to reconcile.
            var state = candidates.FirstOrDefault(s => s.SourcePosition == position)
                ?? candidates.FirstOrDefault(s => s.SourceName == source.Name);
            if (state is null)
                continue;

            var changed = state.FullVerifyRequired || state.SourceName != source.Name || state.DeviceRootNodeId != job.DeviceRootNodeId;
            // A date in the future is a clock that was set back: reconcile rather than wait for it.
            var next = NextReconciliation(state.LastFullVerifyAt, now, _options.FullVerifyInterval, _options.ClockSkewWarning);
            var at = changed || next is null ? history.ReceivedAt : next;
            if (earliest is null || at < earliest)
                earliest = at;
        }

        return earliest;
    }
}
