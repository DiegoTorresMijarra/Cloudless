using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Ingest.Application.Health;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Uploads;

/// <summary>Issue 0150 (ingest.md 12.11). Only calls <see cref="GetIngestHealth"/>.</summary>
public static class IngestHealthEndpoints
{
    public static IEndpointRouteBuilder MapIngestHealthEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/admin/health/ingest", async (ICurrentPrincipalAccessor accessor, GetIngestHealth health, HttpContext http, CancellationToken ct) =>
        {
            var result = await health.ExecuteAsync(accessor.Current!, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Code is { } code
                ? Results.Problem(statusCode: StatusCodes.Status403Forbidden, extensions: new Dictionary<string, object?> { ["code"] = code })
                : Results.Ok(result.Value);
        }).RequireCurrentPrincipal();
        return routes;
    }
}
