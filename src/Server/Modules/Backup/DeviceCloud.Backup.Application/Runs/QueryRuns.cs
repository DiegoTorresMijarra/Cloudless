using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>A Run in the history of a Job (backup.md 7.1).</summary>
public sealed record RunSummaryView(Guid Id, string State, string? PlanPhase, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? EndReason, RunStatsView Stats);

public sealed record RunPageView(IReadOnlyList<RunSummaryView> Items, string? NextCursor);

public sealed record RunIssueDetail(string Source, string Path, string Code, string Severity);

public sealed record RunIssuesView(IReadOnlyList<RunIssueDetail> Items, bool Truncated);

public sealed record DeviceStatusJob(Guid Id, string Name, LastRunSummary? LastRun, DateTimeOffset? OverdueSince);

public sealed record DeviceStatusView(DateTimeOffset? LastContactAt, int? ProtocolVersion, IReadOnlyList<DeviceStatusJob> Jobs);

/// <summary>Issue 0127: the history, the incidents and the status of a Device for the PWA, for the owner and the managers.</summary>
public sealed class QueryRuns(JobSupport support, IBackupJobRepository jobs, IBackupRunRepository runs, IRunPlanRepository plans, IDeviceBackupStateStore states,
    IAdministrationScope scope)
{
    public const int MaxLimit = 200;

    public Task<JobOutcome<RunPageView>> ListRunsAsync(CurrentPrincipal principal, Guid jobId, string? cursor, int? limit, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Ok(new RunPageView([], null)));

    public Task<JobOutcome<RunIssuesView>> GetIssuesAsync(CurrentPrincipal principal, Guid runId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Ok(new RunIssuesView([], false)));

    public Task<JobOutcome<DeviceStatusView>> GetDeviceStatusAsync(CurrentPrincipal principal, Guid deviceId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Ok(new DeviceStatusView(null, null, [])));

    internal (JobSupport, IBackupJobRepository, IBackupRunRepository, IRunPlanRepository, IDeviceBackupStateStore, IAdministrationScope) Deps { get; } =
        (support, jobs, runs, plans, states, scope);
}
