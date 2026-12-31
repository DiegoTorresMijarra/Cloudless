using DeviceCloud.Identity.Contracts;
using System.Text.Json.Serialization;
using DeviceCloud.Api.Security;
using DeviceCloud.Storage.Application.Health;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Storage;

/// <summary>A store that cannot tell its size (S3) has no <c>totalBytes</c> nor <c>freeBytes</c> in the answer.</summary>
public sealed record BlobStoreHealthResponse(
    string Provider,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? TotalBytes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? FreeBytes,
    bool Warn);

public sealed record StorageHealthResponse(BlobStoreHealthResponse BlobStore, IReadOnlyList<MaintenanceHealth> Maintenance, ThumbnailBacklogHealth Thumbnails);

/// <summary>Issue 0150 (storage.md 12.7). Only calls <see cref="GetStorageHealth"/>.</summary>
public static class StorageHealthEndpoints
{
    public static IEndpointRouteBuilder MapStorageHealthEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/admin/health/storage", (ICurrentPrincipalAccessor accessor, GetStorageHealth health, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var view = await health.ExecuteAsync(accessor.Current!, http.Connection.RemoteIpAddress?.ToString(), ct);
                var store = view.BlobStore;
                return Results.Ok(new StorageHealthResponse(
                    new BlobStoreHealthResponse(store.Provider, store.TotalBytes, store.FreeBytes, store.Warn), view.Maintenance, view.Thumbnails));
            })).RequireCurrentPrincipal();
        return routes;
    }
}
