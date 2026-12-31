using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Storage.Application.Quota;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Storage;

/// <summary>Body of <c>PUT /api/admin/users/{id}/quota</c>. Null removes the limit.</summary>
public sealed record SetUserQuotaRequest(long? QuotaBytes);

/// <summary>A Space of the user with its usage (storage.md 9.3).</summary>
public sealed record SpaceStorageDto(Guid Id, string Name, string Kind, long UsedBytes, long? QuotaBytes, long ReservedBytes);

/// <summary>Usage of a user against their quota (storage.md 9.3). <c>Percent</c> is capped at 100 and null without a quota.</summary>
public sealed record UserStorageResponse(Guid UserId, long UsedBytes, long? QuotaBytes, double? Percent, IReadOnlyList<SpaceStorageDto> Spaces, long ReservedBytes)
{
    public static UserStorageResponse From(UserStorageView v) =>
        new(v.UserId, v.UsedBytes, v.QuotaBytes, v.Percent, v.Spaces.Select(s => new SpaceStorageDto(s.Id, s.Name, s.Kind, s.UsedBytes, s.QuotaBytes, s.ReservedBytes)).ToList(), v.ReservedBytes);
}

/// <summary>User usage and quota endpoints (issue 0056, storage.md 9.3). They only call <see cref="StorageQuotas"/>.</summary>
public static class QuotaEndpoints
{
    public static IEndpointRouteBuilder MapQuotaEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/me/storage", (ICurrentPrincipalAccessor accessor, StorageQuotas quotas, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok(UserStorageResponse.From(await quotas.GetMyStorageAsync(accessor.Current!, ct))))).RequireCurrentPrincipal();

        routes.MapGet("/api/admin/users/{id:guid}/storage", (Guid id, ICurrentPrincipalAccessor accessor, StorageQuotas quotas, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
                Results.Ok(UserStorageResponse.From(await quotas.GetUserStorageAsync(accessor.Current!, id, Source(http), ct))))).RequireCurrentPrincipal();

        routes.MapPut("/api/admin/users/{id:guid}/quota", (Guid id, SetUserQuotaRequest request, ICurrentPrincipalAccessor accessor, StorageQuotas quotas, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await quotas.SetUserQuotaAsync(accessor.Current!, id, request.QuotaBytes, Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal();

        return routes;
    }

    private static string? Source(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
