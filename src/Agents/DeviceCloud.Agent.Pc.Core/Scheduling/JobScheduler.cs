using System.Net;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

/// <summary>
/// The loop of the pauta (agente-pc.md 5): asks for the Jobs, and launches at most one due Run in each pass. It is meant to be called
/// from one place at a time.
/// </summary>
public sealed class JobScheduler(
    JobsPoller poller,
    IAgentStateStore store,
    IDeviceConditions conditions,
    IRunLauncher runs,
    IJobRunGate gate,
    TimeProvider time,
    SchedulerOptions? options = null,
    Action<string>? log = null)
{
    private readonly SchedulerOptions _options = options ?? new();
    private readonly DueJobQueue _queue = new(store, options);
    private readonly Action<string>? _log = log;

    // Jobs whose Run could not be opened: until a moment, or until the next periodic query.
    private readonly Dictionary<Guid, DateTimeOffset?> _held = [];

    // What has been asked for on this device, each time with a new number, so that a launch only satisfies what was asked before it.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, long> _requested = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<Guid> _asked = new();
    private long _requests;
    private Dictionary<Guid, long> _taken = [];

    // When the Run of a Job was last deferred: those go after the rest, so one that keeps failing does not take every turn.
    private readonly Dictionary<Guid, DateTimeOffset> _deferredAt = [];
    private DateTimeOffset? _polledAt;

    /// <summary>Why nothing else will be done until the agent is linked again or updated; null while working.</summary>
    public PollResult? StoppedBy { get; private set; }

    /// <summary>
    /// Passes until the agent has to be linked again or updated, or the token is cancelled. A pass that fails does not end the loop: it
    /// is logged and the next one waits longer each time, up to the interval of the query of Jobs.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var wait = _options.TickInterval;
        while (StoppedBy is null)
        {
            try
            {
                await TickAsync(cancellationToken).ConfigureAwait(false);
                wait = _options.TickInterval;
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Only the type: the message of an unknown failure may carry secrets.
                _log?.Invoke($"A pass of the scheduler failed and will be retried: {e.GetType().Name}");
                await Task.Delay(wait, time, cancellationToken).ConfigureAwait(false);
                wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, Math.Max(_options.JobsPollInterval.Ticks, _options.TickInterval.Ticks)));
                continue;
            }

            await Task.Delay(_options.TickInterval, time, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>One pass; true when a Run was launched.</summary>
    public async Task<bool> TickAsync(CancellationToken cancellationToken = default)
    {
        if (StoppedBy is not null)
            return false;

        var now = time.GetUtcNow();
        var clockSetBack = now < _polledAt - _options.ClockSkewWarning;
        if (clockSetBack || _polledAt is null || now - _polledAt >= _options.JobsPollInterval)
        {
            foreach (var jobId in _held.Where(h => clockSetBack || h.Value is null).Select(h => h.Key).ToList())
                _held.Remove(jobId);
            if (!await PollAsync(cancellationToken).ConfigureAwait(false))
                return false;
        }

        var queue = await _queue.GetDueAsync(now, cancellationToken, TakeRequests()).ConfigureAwait(false);
        foreach (var due in queue.OrderBy(d => _deferredAt.GetValueOrDefault(d.Job.Id)))
        {
            var jobId = due.Job.Id;
            if (_held.TryGetValue(jobId, out var until) && (until is null || now < until))
                continue;
            if (_options.RequestedOnly && !_requested.ContainsKey(jobId))
                continue;
            if (due.Trigger == RunTrigger.Scheduled && !await ConditionsMetAsync(due.Job.Schedule, cancellationToken).ConfigureAwait(false))
                continue;
            using var lease = gate.TryEnter(jobId);
            if (lease is null)
                continue;

            _held.Remove(jobId);
            var outcome = await LaunchAsync(due, cancellationToken).ConfigureAwait(false);
            if (outcome.Kind == RunOutcomeKind.Deferred)
            {
                _held[jobId] = outcome.RetryAfter is { } wait ? time.GetUtcNow() + wait : null;
                _deferredAt[jobId] = time.GetUtcNow();
            }
            else
            {
                _deferredAt.Remove(jobId);
                // A Run that was already open may have been past what has been asked for since: another one follows it.
                if (due.Resume is null && _taken.TryGetValue(jobId, out var asked))
                    _requested.TryRemove(new KeyValuePair<Guid, long>(jobId, asked));
                await _queue.MarkLaunchedAsync(jobId, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                if (due is { Trigger: RunTrigger.Manual, Resume: null })
                    await ConsumeRequestAsync(jobId, cancellationToken).ConfigureAwait(false);
                await PollAsync(cancellationToken).ConfigureAwait(false);
            }

            return true;
        }

        return false;
    }

    /// <summary>Makes a job due at once, as asked for on this device. It stays asked for until a new Run of it is launched.</summary>
    public void RequestRun(Guid jobId)
    {
        _requested[jobId] = Interlocked.Increment(ref _requests);
        _asked.Enqueue(jobId);
    }

    public void CancelRequest(Guid jobId) => _requested.TryRemove(jobId, out _);

    // A new request lifts what was holding the job; the rest of the state belongs to the thread that ticks.
    private HashSet<Guid> TakeRequests()
    {
        while (_asked.TryDequeue(out var jobId))
            _held.Remove(jobId);
        _taken = _requested.ToArray().ToDictionary();
        return [.. _taken.Keys];
    }

    // False when the scheduler has to stop.
    private async Task<bool> PollAsync(CancellationToken cancellationToken)
    {
        var result = await poller.PollAsync(cancellationToken).ConfigureAwait(false);
        _polledAt = time.GetUtcNow();
        if (result is PollResult.RelinkRequired or PollResult.ProtocolUnsupported)
            StoppedBy = result;
        return StoppedBy is null;
    }

    private async Task<RunOutcome> LaunchAsync(DueRun due, CancellationToken cancellationToken)
    {
        try
        {
            return await runs.RunAsync(due, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (e is ProtocolException { Status: HttpStatusCode.UpgradeRequired })
                StoppedBy = PollResult.ProtocolUnsupported;
            // A rejected credential: the next pass asks for the Jobs at once, which records it and stops (agente-pc.md 12).
            if (e is ProtocolException { Code: "invalid_grant" } or ProtocolException { Status: HttpStatusCode.Unauthorized })
                _polledAt = null;
            return new RunOutcome(RunOutcomeKind.Deferred, (e as ProtocolException)?.RetryAfter);
        }
    }

    private async Task<bool> ConditionsMetAsync(AgentSchedule schedule, CancellationToken cancellationToken) =>
        (!schedule.WifiOnly
            || await conditions.IsOnUnmeteredNetworkAsync(cancellationToken).ConfigureAwait(false) != ConditionState.NotMet)
        && (!schedule.ChargingOnly
            || await conditions.IsOnExternalPowerAsync(cancellationToken).ConfigureAwait(false) != ConditionState.NotMet);

    // The server clears the mark when the Run is opened. It is cleared here too, so that it is not executed again without network, and
    // the ETag is forgotten: a new request would give the same answer as the one already followed.
    private async Task ConsumeRequestAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var copies = (await store.GetJobCopiesAsync(cancellationToken).ConfigureAwait(false))
            .Select(c => c.JobId == jobId
                ? c with { Json = JsonSerializer.Serialize(DueJobQueue.Read(c) with { RunRequested = false }, ProtocolJson.Options) }
                : c)
            .ToList();
        await store.ReplaceJobCopiesAsync(copies, null, cancellationToken).ConfigureAwait(false);
    }
}
