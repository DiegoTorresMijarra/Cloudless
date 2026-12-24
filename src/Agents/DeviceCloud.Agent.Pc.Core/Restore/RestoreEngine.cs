using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;

namespace DeviceCloud.Agent.Pc.Core.Restore;

public sealed record RestoreEngineOptions
{
    /// <summary>Wait after a failed request before asking again.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How often an in-place restore asks for a Job that is running.</summary>
    public TimeSpan GatePollInterval { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>Restores files of the device without writing outside the destination or losing what was there.</summary>
#pragma warning disable CS9113 // skeleton
public sealed class RestoreEngine(
    IRestoreClient client,
    IFileSystem fileSystem,
    ITrashBin trashBin,
    IAgentStateStore state,
    IJobRunGate gate,
    TimeProvider time,
    RestoreEngineOptions? options = null)
{
    public static string DefaultFolderName(DateTimeOffset localNow) => "DeviceCloud-Restore";

    public Task<RestoreReport> RunAsync(RestoreRequest request, CancellationToken ct) =>
        Task.FromResult(new RestoreReport(null, []));
}
