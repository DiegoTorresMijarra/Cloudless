using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Client.Tus;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

public enum RunStatus
{
    Completed,
    QuotaExceeded,
    Rejected,
    RunEnded,
    Failed,
}

public sealed record RunOutcome(
    RunStatus Status, Guid? LocalRunId = null, string? Code = null, TimeSpan? RetryAfter = null, RunReport? Report = null);

/// <summary>Runs one job from start to end.</summary>
public sealed class RunExecutor(
    IBackupProtocolClient client,
    ITusUploader tus,
    IAgentStateStore state,
    IFileSystem files,
    IProcessEnvironment environment,
    IDeviceConditions conditions,
    BandwidthLimiter limiter,
    TimeProvider time,
    RunOptions? options = null,
    Action<string>? log = null)
{
    public Task<RunOutcome> RunAsync(AgentJob job, ProtocolLimits limits, RunTrigger trigger, CancellationToken ct)
    {
        _ = (client, tus, state, files, environment, conditions, limiter, time, options, log);
        return Task.FromResult(new RunOutcome(RunStatus.RunEnded));
    }
}
