#pragma warning disable CS9113
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

public sealed class DueJobQueue(IAgentStateStore store, SchedulerOptions? options = null)
{
    public Task<IReadOnlyList<DueRun>> GetDueAsync(DateTimeOffset now, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DueRun>>([]);
}
