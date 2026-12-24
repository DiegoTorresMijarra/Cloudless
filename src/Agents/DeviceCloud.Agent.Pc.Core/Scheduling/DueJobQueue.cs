using System.Globalization;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

/// <summary>The due Runs, the longest waiting first (agente-pc.md 5).</summary>
public sealed class DueJobQueue(IAgentStateStore store, SchedulerOptions? options = null)
{
    private readonly SchedulerOptions _options = options ?? new();
    private readonly ScheduleEvaluator _evaluator = new(options);

    public async Task<IReadOnlyList<DueRun>> GetDueAsync(
        DateTimeOffset now, CancellationToken cancellationToken = default, IReadOnlySet<Guid>? requested = null)
    {
        var unfinished = (await store.GetUnfinishedRunsAsync(cancellationToken).ConfigureAwait(false)).ToLookup(r => r.JobId);
        var allSources = await store.GetSourceStatesAsync(cancellationToken).ConfigureAwait(false);
        var due = new List<DueRun>();
        foreach (var copy in await store.GetJobCopiesAsync(cancellationToken).ConfigureAwait(false))
        {
            var job = Read(copy);
            if (requested?.Contains(copy.JobId) == true)
                job = job with { RunRequested = true };
            var latest = await store.GetLatestRunAsync(copy.JobId, cancellationToken).ConfigureAwait(false);
            var anchor = await AnchorAsync(copy, latest?.StartedAt, now, cancellationToken).ConfigureAwait(false);
            List<SourceState> sources = [.. allSources.Where(s => s.JobId == copy.JobId)];
            var history = new JobHistory(anchor, latest?.StartedAt, unfinished[copy.JobId].FirstOrDefault(), copy.ReceivedAt, sources);
            if (_evaluator.Evaluate(job, history, now) is { } run)
                due.Add(run);
        }

        return [.. due.OrderBy(r => r.DueAt).ThenBy(r => r.Job.Id)];
    }

    internal static AgentJob Read(JobCopy copy) => JsonSerializer.Deserialize<AgentJob>(copy.Json, ProtocolJson.Options)!;

    internal static string RegisteredKey(Guid jobId) => $"jobRegisteredAt:{jobId}";

    internal static string ClockAnchorKey(Guid jobId) => $"jobClockAnchor:{jobId}";

    /// <summary>
    /// Records a launch by this clock. It only matters while the latest Run of the Job is dated in the future, which would otherwise keep
    /// hiding the ones opened since.
    /// </summary>
    public Task MarkLaunchedAsync(Guid jobId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        store.SetConfigAsync(
            new Dictionary<string, string?> { [ClockAnchorKey(jobId)] = now.ToString("O", CultureInfo.InvariantCulture) }, cancellationToken);

    // The start of the last Run, or when the Job was first seen. One in the future means that the clock was set back: the pauta counts
    // again from now, and that moment is kept so that it does not slide.
    private async Task<DateTimeOffset> AnchorAsync(JobCopy copy, DateTimeOffset? lastStart, DateTimeOffset now, CancellationToken ct)
    {
        var anchor = lastStart ?? await ReadTimeAsync(RegisteredKey(copy.JobId), ct).ConfigureAwait(false) ?? copy.ReceivedAt;
        var limit = now + _options.ClockSkewWarning;
        if (anchor <= limit)
            return anchor;

        if (await ReadTimeAsync(ClockAnchorKey(copy.JobId), ct).ConfigureAwait(false) is { } kept && kept <= limit)
            return kept;
        await MarkLaunchedAsync(copy.JobId, now, ct).ConfigureAwait(false);
        return now;
    }

    private async Task<DateTimeOffset?> ReadTimeAsync(string key, CancellationToken ct) =>
        DateTimeOffset.TryParse(await store.GetConfigAsync(key, ct).ConfigureAwait(false), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)
            ? time
            : null;
}
