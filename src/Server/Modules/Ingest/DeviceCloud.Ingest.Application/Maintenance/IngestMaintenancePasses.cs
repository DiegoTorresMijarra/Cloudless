using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Ingest.Application.Maintenance;

/// <summary>Pass of <c>ExpireInactiveUploads</c> (ingest.md 6.7): the lock, the record and the work.</summary>
public sealed class ExpireInactiveUploadsPass(IngestMaintenance maintenance, ExpireInactiveUploads work) : IIngestMaintenancePass
{
    public Task<MaintenanceOutcome> RunAsync(CancellationToken ct) => maintenance.RunAsync(IngestMaintenanceKind.ExpireUploads, work.RunAsync, ct);
}

/// <summary>Pass of <c>CleanStaging</c> (ingest.md 6.7): the lock, the record and the work.</summary>
public sealed class CleanStagingPass(IngestMaintenance maintenance, CleanStaging work) : IIngestMaintenancePass
{
    public Task<MaintenanceOutcome> RunAsync(CancellationToken ct) => maintenance.RunAsync(IngestMaintenanceKind.CleanStaging, work.RunAsync, ct);
}
