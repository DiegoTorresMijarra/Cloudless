using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Ingest.Application.Ports;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Backup;

public static class ProtocolEndpoints
{
    /// <summary>Issue 0108: <c>GET /api/backup/protocol</c>, the negotiation. A Device Session needs no version header.</summary>
    public static IEndpointRouteBuilder MapBackupProtocolEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/backup/protocol", (IBackupSettings backup, IIngestSettings ingest) =>
            {
                var b = backup.Current;
                var i = ingest.Current;
                return Results.Json(new ProtocolInfo(ProtocolVersions.Current, ProtocolVersions.Minimum, ProtocolVersions.Supported,
                    new ProtocolLimits(b.ManifestBatchMaxEntries, b.ManifestBatchMaxBytes, b.PlanMaxEntries, b.PathMaxChars, b.PathMaxSegments,
                        i.MaxFileBytes, i.MaxPatchBytes, i.MaxConcurrentPatchesPerDevice, b.ProtocolRequestsPerMinute, b.TusRequestsPerMinute,
                        (int)b.RunInactivityTimeout.TotalMinutes, (int)b.MaxRunDuration.TotalDays,
                        b.RestoreRequestsPerMinute, b.MaxConcurrentRestoreDownloadsPerDevice)), ProtocolJson.Options);
            })
            .RequireDeviceSession("backup.protocol");
        return routes;
    }
}
