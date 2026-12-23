using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Ingest.Application.Health;

public sealed record StagingHealth(long TotalBytes, long FreeBytes, long CommittedBytes, long MinFreeBytes, bool Warn);

public sealed record IngestLastRun(DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status);

public sealed record IngestMaintenanceHealth(string Kind, IngestLastRun? LastRun, bool Running);

public sealed record IngestHealthView(StagingHealth Staging, OpenUploadCounts OpenUploads, IReadOnlyList<IngestMaintenanceHealth> Maintenance);

/// <summary>Either the view or the code of the refusal.</summary>
public sealed record IngestHealthResult(IngestHealthView? Value, string? Code);

/// <summary>Issue 0150 (ingest.md 12.11).</summary>
#pragma warning disable CS9113 // skeleton
public sealed class GetIngestHealth(
    IUploadStagingStore staging, IUploadRepository uploads, IIngestMaintenanceRuns runs, IIngestSettings settings, IAuditLog audit, TimeProvider clock)
{
    public const string SuperadminRequired = "superadmin_required";
    public const string InteractiveSessionRequired = "interactive_session_required";
    public const string Operation = "health.get";

    public Task<IngestHealthResult> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new IngestHealthResult(new IngestHealthView(new StagingHealth(0, 0, 0, 0, false), new OpenUploadCounts(0, 0), []), null));
}
