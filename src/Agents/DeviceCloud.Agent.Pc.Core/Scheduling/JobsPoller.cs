#pragma warning disable CS9113
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

public sealed class JobsPoller(IBackupProtocolClient client, IAgentStateStore store, TimeProvider time, SchedulerOptions? options = null, Action<string>? log = null)
{
    public Task<PollResult> PollAsync(CancellationToken cancellationToken = default) => Task.FromResult(PollResult.Unavailable);
}
