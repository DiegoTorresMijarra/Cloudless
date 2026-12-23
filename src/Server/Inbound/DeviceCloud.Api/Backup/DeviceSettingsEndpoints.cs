using DeviceCloud.Api.Security;
using DeviceCloud.Backup.Application.Devices;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DeviceCloud.Api.Backup;

/// <summary>Body of <c>PUT /api/backup/devices/{id}/settings</c>; a null limit removes it.</summary>
public sealed record DeviceSettingsRequest(long? UploadBandwidthLimitBytesPerSecond);

public sealed record DeviceSettingsDto(long? UploadBandwidthLimitBytesPerSecond, int Version);

public static class DeviceSettingsEndpoints
{
    /// <summary>Issue 0179: settings of a Device (backup.md 15.1).</summary>
    public static IEndpointRouteBuilder MapBackupDeviceSettingsEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/backup/devices/{deviceId:guid}/settings", async (Guid deviceId, HttpContext http, GetDeviceSettings useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), deviceId, Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                var view = result.Value!;
                http.Response.Headers.ETag = $"\"{view.Version}\"";
                return Results.Json(new DeviceSettingsDto(view.UploadBandwidthLimitBytesPerSecond, view.Version), ProtocolJson.Options);
            })
            .RequireManageSession("backup.devices.settings.get");

        routes.MapPut("/api/backup/devices/{deviceId:guid}/settings", async (Guid deviceId, DeviceSettingsRequest body, HttpContext http, UpdateDeviceSettings useCase, CancellationToken ct) =>
            {
                var result = await useCase.ExecuteAsync(Principal(http), deviceId, body.UploadBandwidthLimitBytesPerSecond, IfMatch(http), Address(http), ct);
                if (!result.IsOk) return JobEndpoints.Problem(result.Code!);
                http.Response.Headers.ETag = $"\"{result.Value!.Version}\"";
                return Results.NoContent();
            })
            .RequireManageSession("backup.devices.settings.update");
        return routes;
    }

    private static CurrentPrincipal Principal(HttpContext http) => http.RequestServices.GetRequiredService<ICurrentPrincipalAccessor>().Current!;

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    /// <summary>The expected version from <c>If-Match</c>: null when absent or <c>*</c>; -1 (never equal to a version) when it cannot be read.</summary>
    private static int? IfMatch(HttpContext http)
    {
        var raw = http.Request.Headers.IfMatch.ToString().Trim();
        if (raw.Length == 0 || raw == "*") return null;
        if (raw.StartsWith("W/", StringComparison.Ordinal)) raw = raw[2..];
        return int.TryParse(raw.Trim('"'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1;
    }
}
