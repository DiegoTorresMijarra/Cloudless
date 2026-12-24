#pragma warning disable CS9113
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

/// <summary>Polls the Jobs and launches the due Runs, one at a time (agente-pc.md 5, 13).</summary>
public sealed class JobScheduler(JobsPoller poller, IAgentStateStore store, IDeviceConditions conditions, IRunLauncher runs, IJobRunGate gate,
    TimeProvider time, SchedulerOptions? options = null)
{
    /// <summary>Set when the credential or the protocol no longer work: nothing else is asked for.</summary>
    public PollResult? StoppedBy { get; private set; }

    /// <summary>One pass; true when a Run was launched.</summary>
    public Task<bool> TickAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
}
