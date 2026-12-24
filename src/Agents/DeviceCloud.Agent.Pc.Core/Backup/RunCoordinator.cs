using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

#pragma warning disable CS9113 // skeleton
/// <summary>Takes one job from opening its run to closing its plan (agente-pc.md 4.8, 4.9 and 4.12).</summary>
public sealed class RunCoordinator(
    IBackupProtocolClient client,
    IAgentStateStore state,
    IFileSystem files,
    IProcessEnvironment environment,
    TimeProvider time,
    RunOptions? options = null,
    Action<string>? log = null)
{
    public Task<PlanningResult> RunAsync(AgentJob job, ProtocolLimits limits, RunTrigger trigger, CancellationToken ct) =>
        Task.FromResult(new PlanningResult(PlanningStatus.RunEnded));
}
