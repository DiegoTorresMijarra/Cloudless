using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

/// <summary>Settings of the pauta (agente-pc.md 5, 13); local proposals unless said otherwise.</summary>
public sealed record SchedulerOptions
{
    /// <summary>A run-now of the command line in the foreground: nothing starts because of its schedule.</summary>
    public bool RequestedOnly { get; init; }

    public TimeSpan JobsPollInterval { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan FullVerifyInterval { get; init; } = TimeSpan.FromDays(7);
    public TimeSpan ClockSkewWarning { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan TickInterval { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>A Run of a Job that is due since <paramref name="DueAt"/>.</summary>
/// <param name="Resume">The unfinished local Run to continue instead of opening one.</param>
public sealed record DueRun(AgentJob Job, RunTrigger Trigger, LocalRunKind Kind, DateTimeOffset DueAt, LocalRun? Resume = null);

/// <summary>What the agent knows about a Job when deciding whether it is due.</summary>
/// <param name="Anchor">Start of the last finished Run, or when the Job was first seen.</param>
/// <param name="ReceivedAt">When the copy of the Job was received.</param>
public sealed record JobHistory(DateTimeOffset Anchor, DateTimeOffset? LastStartedAt, LocalRun? OpenRun, DateTimeOffset ReceivedAt, IReadOnlyList<SourceState> Sources);

public enum RunOutcomeKind
{
    /// <summary>A Run was opened, whatever its result.</summary>
    Completed,

    /// <summary>Nothing was opened (no network, 429, job_disabled...).</summary>
    Deferred,
}

public sealed record RunOutcome(RunOutcomeKind Kind, TimeSpan? RetryAfter = null);

/// <summary>Opens and drives one Run (0201 joins it with the run coordinator).</summary>
public interface IRunLauncher
{
    Task<RunOutcome> RunAsync(DueRun due, CancellationToken cancellationToken);
}

/// <summary>Serializes whatever works on a Job: its Runs and an in-place restore (0204).</summary>
public interface IJobRunGate
{
    /// <summary>Null when the Job is busy; disposing frees it.</summary>
    IDisposable? TryEnter(Guid jobId);
}

public sealed class JobRunGate : IJobRunGate
{
    private readonly HashSet<Guid> _busy = [];

    public IDisposable? TryEnter(Guid jobId)
    {
        lock (_busy)
            return _busy.Add(jobId) ? new Lease(this, jobId) : null;
    }

    private sealed class Lease(JobRunGate gate, Guid jobId) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (gate._busy)
            {
                if (!_disposed)
                    gate._busy.Remove(jobId);
                _disposed = true;
            }
        }
    }
}

public enum PollResult { Updated, NotModified, Unavailable, RelinkRequired, ProtocolUnsupported }
