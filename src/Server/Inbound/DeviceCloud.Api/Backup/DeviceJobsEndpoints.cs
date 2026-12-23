using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

public static class DeviceJobsEndpoints
{
    /// <summary>Issue 0110: <c>GET /api/backup/device/jobs</c>, the Jobs of the calling Device with an <c>ETag</c> (protocolo-backup.md 4.2).</summary>
    public static IEndpointRouteBuilder MapBackupDeviceJobEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/backup/device/jobs", async (HttpContext http, GetDeviceJobs useCase, CancellationToken ct) =>
            {
                var principal = http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;
                // The version filter has already checked the header; the endpoint only needs the number to record it.
                var version = int.TryParse(http.Request.Headers[ProtocolHeaders.Protocol].ToString(), out var v) ? v : ProtocolVersions.Current;
                var result = await useCase.ExecuteAsync(principal, http.Request.Headers.IfNoneMatch.ToString(), version, http.Connection.RemoteIpAddress?.ToString(),
                    http.Request.Headers[ProtocolHeaders.Agent].ToString(), ct);
                if (!result.IsOk)
                {
                    var status = JobEndpoints.StatusOf(result.Code!);
                    return Results.Problem(statusCode: status, title: result.Code, extensions: new Dictionary<string, object?> { ["code"] = result.Code });
                }

                http.Response.Headers.ETag = $"\"{result.Value!.ETag}\"";
                if (result.Value.NotModified) return Results.StatusCode(StatusCodes.Status304NotModified);
                return Results.Json(ToResponse(result.Value), ProtocolJson.Options);
            })
            .RequireDeviceSession("device.jobs");
        return routes;
    }

    private static DeviceJobsResponse ToResponse(DeviceJobsView v) =>
        new(v.DeviceId, v.ServerTime, [.. v.Jobs.Select(j => new AgentJob(j.Id, j.Name, j.Revision, j.Enabled, j.DeviceRootNodeId,
            Enum.Parse<DeleteMode>(j.DeleteMode, ignoreCase: true), ToSchedule(j.Schedule), [.. j.Sources.Select(s => new AgentJobSource(s.Name, s.ClientPath, ToFilters(s.Filters)))],
            ToFilters(j.Filters), j.RunRequested))],
            new AgentDeviceSettings(v.UploadBandwidthLimitBytesPerSecond));

    private static AgentSchedule ToSchedule(ScheduleInput s) =>
        new(Enum.Parse<ScheduleKind>(s.Kind, ignoreCase: true), s.IntervalMinutes, s.Cron, s.TimeZone, s.WifiOnly, s.ChargingOnly);

    private static AgentFilters? ToFilters(FiltersInput? f) => f is null ? null : new AgentFilters(f.Include ?? [], f.Exclude ?? [], f.MaxFileSizeBytes, f.ExcludeHidden);
}
