using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Releases;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Application.Devices;
namespace DeviceCloud.Backup.Application.Runs;

/// <summary>A Run in the history of a Job (backup.md 7.1).</summary>
public sealed record RunSummaryView(Guid Id, string State, string? PlanPhase, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? EndReason, RunStatsView Stats);

public sealed record RunPageView(IReadOnlyList<RunSummaryView> Items, string? NextCursor);

public sealed record RunIssueDetail(string Source, string Path, string Code, string Severity);

public sealed record RunIssuesView(IReadOnlyList<RunIssueDetail> Items, bool Truncated);

public sealed record DeviceStatusJob(Guid Id, string Name, LastRunSummary? LastRun, DateTimeOffset? OverdueSince, DateTimeOffset? LastSuccessfulRunAt);

public sealed record DeviceStatusView(DateTimeOffset? LastContactAt, int? ProtocolVersion, IReadOnlyList<DeviceStatusJob> Jobs,
    DeviceBackupAgent? Agent = null, DateTimeOffset? ProtocolRejectedAt = null,
    string? LatestAgentVersion = null, bool UpdateAvailable = false);

/// <summary>Issue 0127: the history, the incidents and the status of a Device for the PWA, for the owner and the managers.</summary>
public sealed class QueryRuns(JobSupport support, IBackupJobRepository jobs, IBackupRunRepository runs, IRunPlanRepository plans, IDeviceBackupStateStore states,
    IAdministrationScope scope, IAgentReleaseCatalog releases)
{
    public const int MaxLimit = 200;
    private const int DefaultLimit = 50;

    /// <summary>The Runs of a Job, newest first, with their stats. The owner, the managers of the owner and an AI credential of the owner that reads the DeviceRoot; anyone else gets <c>job_not_found</c> and an audit.</summary>
    public async Task<JobOutcome<RunPageView>> ListRunsAsync(CurrentPrincipal principal, Guid jobId, string? cursor, int? limit, string? sourceAddress, CancellationToken ct)
    {
        var job = await jobs.GetAsync(new BackupJobId(jobId), ct);
        if (job is null || job.IsDeleted) return JobOutcome.Fail<RunPageView>(JobErrorCodes.JobNotFound);
        var allowed = AiAccess.IsAi(principal)
            ? job.OwnerUserId.Value == principal.UserId
                && await support.AuthorizeAsync(principal, NodeActions.Read, job.DeviceRootNodeId.Value, ct) is AuthorizationDecision.Allowed
            : job.OwnerUserId.Value == principal.UserId && principal is { Type: PrincipalType.User, SessionKind: SessionKind.Pwa }
                || await RunAccess.ManagesAsync(scope, principal, job.OwnerUserId.Value, ct);
        if (!allowed)
        {
            await support.DeniedAsync(principal, "runs.list", JobErrorCodes.JobNotFound, job.DeviceRootNodeId.Value, jobId, sourceAddress, ct);
            return JobOutcome.Fail<RunPageView>(JobErrorCodes.JobNotFound);
        }

        Page<BackupRun> page;
        try
        {
            page = await runs.ListByJobAsync(job.Id, new RunQuery(cursor, Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit)), ct);
        }
        catch (FormatException)
        {
            return JobOutcome.Fail<RunPageView>(JobErrorCodes.InvalidCursor);
        }
        var items = page.Items.Select(r =>
        {
            var v = RunViews.Of(r, false, false);
            return new RunSummaryView(v.Id, v.State, v.PlanPhase, v.StartedAt, v.FinishedAt, v.EndReason, RunReports.StatsOf(r));
        }).ToList();
        return JobOutcome.Ok(new RunPageView(items, page.NextCursor));
    }

    /// <summary>The incidents of a Run (source, path, code, severity) with <c>truncated</c>; the same access as reading the Run.</summary>
    public async Task<JobOutcome<RunIssuesView>> GetIssuesAsync(CurrentPrincipal principal, Guid runId, string? sourceAddress, CancellationToken ct)
    {
        var (run, _, code) = await RunAccess.FindForViewAsync(support, runs, scope, principal, runId, "runs.issues", sourceAddress, ct, allowAi: true);
        if (run is null) return JobOutcome.Fail<RunIssuesView>(code!);
        var issues = await plans.ListIssuesAsync(run.Id, ct);
        var report = RunReports.Of(run, issues);
        return JobOutcome.Ok(new RunIssuesView(
            [.. issues.Select(i => new RunIssueDetail(i.SourceName, i.RelativePath, i.Code, i.Severity == IssueSeverity.Error ? "error" : "warning"))], report.Truncated));
    }

    /// <summary>The last contact, the protocol version and the Jobs of a Device with their last Run and the overdue mark.</summary>
    public async Task<JobOutcome<DeviceStatusView>> GetDeviceStatusAsync(CurrentPrincipal principal, Guid deviceId, string? sourceAddress, CancellationToken ct)
    {
        var (device, code) = await support.LoadViewableDeviceAsync(principal, scope, deviceId, "devices.status", sourceAddress, ct);
        if (device is null) return JobOutcome.Fail<DeviceStatusView>(code!);
        var state = await states.GetAsync(new Domain.DeviceId(deviceId), ct);
        var list = await jobs.ListByDeviceAsync(new Domain.DeviceId(deviceId), false, ct);
        var items = new List<DeviceStatusJob>(list.Count);
        foreach (var job in list.OrderBy(j => j.Name, StringComparer.Ordinal))
        {
            var last = (await runs.ListByJobAsync(job.Id, new RunQuery(Limit: 1), ct)).Items.FirstOrDefault();
            items.Add(new DeviceStatusJob(job.Id.Value, job.Name,
                last is null ? null : new LastRunSummary(last.Id.Value, JobView.Snake(last.State), last.StartedAt, last.FinishedAt), job.OverdueSince, job.LastSuccessfulRunAt));
        }
        var agent = state.Agent();
        var update = AgentUpdates.For(agent, await releases.GetAsync(ct));
        return JobOutcome.Ok(new DeviceStatusView(state?.LastContactAt, state?.LastProtocolVersion, items, agent, state?.LastProtocolRejectedAt, update.Latest, update.Available));
    }
}
