using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Ingest.Application.Health;

public sealed record StagingHealth(long TotalBytes, long FreeBytes, long CommittedBytes, long MinFreeBytes, bool Warn);

public sealed record IngestLastRun(DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status);

public sealed record IngestMaintenanceHealth(string Kind, IngestLastRun? LastRun, bool Running);

public sealed record IngestHealthView(StagingHealth Staging, OpenUploadCounts OpenUploads, IReadOnlyList<IngestMaintenanceHealth> Maintenance);

/// <summary>Either the view or the code of the refusal.</summary>
public sealed record IngestHealthResult(IngestHealthView? Value, string? Code);

/// <summary>Issue 0150 (ingest.md 12.11): the Ingest panel. Only a superadmin in the PWA reads it; a refusal is audited, a read is not.</summary>
public sealed class GetIngestHealth(
    IUploadStagingStore staging, IUploadRepository uploads, IIngestMaintenanceRuns runs, IIngestSettings settings, IAuditLog audit, TimeProvider clock)
{
    public const string SuperadminRequired = "superadmin_required";
    public const string InteractiveSessionRequired = "interactive_session_required";
    public const string Operation = "health.get";

    /// <summary>The kebab-case names of the jobs, in the order they are listed.</summary>
    private static readonly (IngestMaintenanceKind Kind, string Name)[] Jobs =
    [
        (IngestMaintenanceKind.ExpireUploads, "expire-uploads"),
        (IngestMaintenanceKind.CleanStaging, "clean-staging"),
    ];

    public async Task<IngestHealthResult> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct)
    {
        var code = principal.Type != PrincipalType.User || principal.SessionKind != SessionKind.Pwa
            ? InteractiveSessionRequired
            : principal.Role != GlobalRole.Superadmin ? SuperadminRequired : null;
        if (code is not null)
        {
            await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(principal.UserId), IngestAuditActions.AccessDenied,
                AuditOutcome.Denied, null, null, new Dictionary<string, string> { ["reason"] = code, ["operation"] = Operation }, sourceAddress), ct);
            return new IngestHealthResult(null, code);
        }

        var capacity = await staging.GetCapacityAsync(ct);
        var committed = await uploads.SumOutstandingStagingBytesAsync(ct);
        var minFree = settings.Current.StagingMinFreeBytes;
        var latest = await runs.ListLatestAsync(ct);
        var maintenance = Jobs.Select(job =>
        {
            var last = latest.FirstOrDefault(r => r.Kind == job.Kind);
            return new IngestMaintenanceHealth(job.Name,
                last is null ? null : new IngestLastRun(last.StartedAt, last.FinishedAt, last.Status),
                last?.Status == MaintenanceStatus.Running);
        }).ToList();

        return new IngestHealthResult(new IngestHealthView(
            new StagingHealth(capacity.TotalBytes, capacity.FreeBytes, committed, minFree, capacity.FreeBytes - committed < 2 * minFree),
            await uploads.CountOpenByKindAsync(ct),
            maintenance), null);
    }
}
