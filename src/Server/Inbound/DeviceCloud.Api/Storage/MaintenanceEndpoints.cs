using DeviceCloud.Api.Security;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Storage;

/// <summary>Answer of <c>POST /api/admin/storage/maintenance/{kind}</c>: the run is already stored as <c>Running</c> and continues in the background.</summary>
public sealed record MaintenanceStartedResponse(Guid RunId);

/// <summary>A <see cref="MaintenanceRun"/> (storage.md 2.1). <c>Status</c> is <c>Running</c>, <c>Succeeded</c> or <c>Failed</c>; <c>ErrorCode</c> is stable and only when it failed.</summary>
public sealed record MaintenanceRunResponse(
    Guid Id, string Kind, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status, IReadOnlyDictionary<string, long> Stats, string? ErrorCode)
{
    public static MaintenanceRunResponse From(MaintenanceRun r) =>
        new(r.Id, MaintenanceAdministration.NameOf(r.Kind), r.StartedAt, r.FinishedAt, r.Status.ToString(), r.Stats, r.ErrorCode);
}

/// <summary>Maintenance endpoints (issue 0060, storage.md 9.3). They only call <see cref="MaintenanceAdministration"/>.</summary>
public static class MaintenanceEndpoints
{
    public static IEndpointRouteBuilder MapMaintenanceEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/admin/storage/maintenance/{kind}", (string kind, ICurrentPrincipalAccessor accessor, MaintenanceAdministration maintenance, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var runId = await maintenance.RunNowAsync(accessor.Current!, kind, Source(http), ct);
                return Results.Accepted($"/api/admin/storage/maintenance?kind={kind}", new MaintenanceStartedResponse(runId));
            })).RequireCurrentPrincipal();

        routes.MapGet("/api/admin/storage/maintenance", (string? kind, ICurrentPrincipalAccessor accessor, MaintenanceAdministration maintenance, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok((await maintenance.ListAsync(accessor.Current!, kind, Source(http), ct)).Select(MaintenanceRunResponse.From).ToList()))).RequireCurrentPrincipal();

        return routes;
    }

    private static string? Source(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
