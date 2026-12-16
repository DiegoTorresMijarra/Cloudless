namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>A Job as the agent reads it (protocolo-backup.md 4.2): no domain types; <c>Filters</c> is null when the Job has none.</summary>
public sealed record AgentJobView(Guid Id, string Name, int Revision, bool Enabled, Guid DeviceRootNodeId, string DeleteMode, ScheduleInput Schedule,
    IReadOnlyList<SourceInput> Sources, FiltersInput? Filters, bool RunRequested);

/// <summary>The answer of <c>GetDeviceJobs</c>. When <see cref="NotModified"/> the list is empty and the caller answers 304.</summary>
public sealed record DeviceJobsView(Guid DeviceId, DateTimeOffset ServerTime, string ETag, bool NotModified, IReadOnlyList<AgentJobView> Jobs);

public sealed class GetDeviceJobs
{
    public GetDeviceJobs(JobSupport support, DeviceCloud.Backup.Application.Ports.IBackupJobRepository jobs, DeviceCloud.Backup.Application.Ports.IDeviceBackupStateStore state)
    {
        _ = (support, jobs, state);
    }

    public Task<JobOutcome<DeviceJobsView>> ExecuteAsync(DeviceCloud.Identity.Contracts.CurrentPrincipal principal, string? ifNoneMatch, int protocolVersion,
        string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Ok(new DeviceJobsView(Guid.Empty, default, "", false, [])));
}
