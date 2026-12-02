using DeviceCloud.Api.Security;
using DeviceCloud.Storage.Application.Versions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Storage;

/// <summary>Body of <c>PUT /api/spaces/{id}/versioning</c> and <c>PUT /api/nodes/{id}/versioning</c>. <c>Confirm</c> accepts that the policy keeps less history.</summary>
public sealed record SetVersioningRequest(bool? Enabled, int? MaxVersions, int? MaxAgeDays, bool? Confirm);

/// <summary>Optional body of <c>DELETE /api/nodes/{id}/versioning</c>.</summary>
public sealed record ConfirmRequest(bool? Confirm);

/// <summary>Answer of <c>GET /api/nodes/{id}/versioning</c> (storage.md 9.2): the own override (null if none), the effective policy and the Node it comes from (null: the Space's).</summary>
public sealed record VersioningOverrideResponse(VersioningDto? Override, VersioningDto Effective, Guid? InheritedFromNodeId);

/// <summary>Versioning policy of a Space and overrides per folder (issue 0059, storage.md 9.1, 9.2).</summary>
public static class VersioningEndpoints
{
    public static IEndpointRouteBuilder MapVersioningEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPut("/api/spaces/{id:guid}/versioning", (Guid id, SetVersioningRequest request, ICurrentPrincipalAccessor accessor, VersioningPolicies useCases, HttpContext http, CancellationToken ct) =>
            request.Enabled is null ? Task.FromResult(StorageProblemResults.From("invalid_policy")) : StorageProblemResults.RunAsync(async () =>
            {
                await useCases.SetSpaceAsync(accessor.Current!, id, CommandOf(request), Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal();

        routes.MapGet("/api/nodes/{id:guid}/versioning", (Guid id, ICurrentPrincipalAccessor accessor, VersioningPolicies useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                var view = await useCases.GetOverrideAsync(accessor.Current!, id, Source(http), ct);
                return Results.Ok(new VersioningOverrideResponse(view.Override is null ? null : Dto(view.Override), Dto(view.Effective), view.InheritedFromNodeId));
            })).RequireCurrentPrincipal();

        routes.MapPut("/api/nodes/{id:guid}/versioning", (Guid id, SetVersioningRequest request, ICurrentPrincipalAccessor accessor, VersioningPolicies useCases, HttpContext http, CancellationToken ct) =>
            request.Enabled is null ? Task.FromResult(StorageProblemResults.From("invalid_policy")) : StorageProblemResults.RunAsync(async () =>
            {
                await useCases.SetOverrideAsync(accessor.Current!, id, CommandOf(request), Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal();

        routes.MapDelete("/api/nodes/{id:guid}/versioning", (Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ConfirmRequest? request, bool? confirm,
                ICurrentPrincipalAccessor accessor, VersioningPolicies useCases, HttpContext http, CancellationToken ct) =>
            StorageProblemResults.RunAsync(async () =>
            {
                await useCases.RemoveOverrideAsync(accessor.Current!, id, request?.Confirm ?? confirm ?? false, Source(http), ct);
                return Results.NoContent();
            })).RequireCurrentPrincipal();

        return routes;
    }

    /// <summary><c>enabled</c> is required: the endpoints answer <c>400 invalid_policy</c> without it, before calling the use case.</summary>
    private static SetVersioningCommand CommandOf(SetVersioningRequest request) =>
        new(request.Enabled!.Value, request.MaxVersions, request.MaxAgeDays, request.Confirm ?? false);

    private static VersioningDto Dto(DeviceCloud.Storage.Application.Spaces.VersioningView v) => new(v.Enabled, v.MaxVersions, v.MaxAgeDays);

    private static string? Source(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
