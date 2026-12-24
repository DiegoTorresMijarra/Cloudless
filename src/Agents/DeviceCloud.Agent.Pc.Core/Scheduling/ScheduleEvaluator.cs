using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

public sealed class ScheduleEvaluator(SchedulerOptions? options = null)
{
    private readonly SchedulerOptions _options = options ?? new();

    public DueRun? Evaluate(AgentJob job, JobHistory history, DateTimeOffset now) => null;
}
