using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Authorization.Application.Directory;
using DeviceCloud.Identity.Application.Login;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Authorization;

public sealed record DirectoryPrincipalResponse(string Type, Guid Id, string Name, string? DisplayName);

public sealed record SharedViaResponse(string Type, Guid Id, string Name);

public sealed record SharedItemResponse(Guid NodeId, Guid SpaceId, string Name, string Kind, SharedViaResponse Via, IReadOnlyList<string> Actions);

public sealed record SharedPageResponse(IReadOnlyList<SharedItemResponse> Items, string? NextCursor);

/// <summary>Directory of principals and «shared with me» (authorization.md 10.1, issue 0087). They only call <see cref="DirectoryService"/>.</summary>
public static class DirectoryEndpoints
{
    /// <param name="sharedRoutes">Where "shared with me" is mapped: it has its own session policy (0217).</param>
    public static IEndpointRouteBuilder MapDirectoryEndpoints(this IEndpointRouteBuilder routes, IEndpointRouteBuilder? sharedRoutes = null)
    {
        routes.MapGet("/api/directory/principals", async (string? q, string? type, ICurrentPrincipalAccessor accessor, DirectoryService service, CancellationToken ct) =>
            AclEndpoints.Respond(await service.SearchPrincipalsAsync(accessor.Current!, q, type, ct),
                v => Results.Ok(v.Select(h => new DirectoryPrincipalResponse(h.Type, h.Id, h.Name, h.DisplayName)).ToList())))
            .RequireInteractiveSession("directory.principals");

        (sharedRoutes ?? routes).MapGet("/api/me/shared", async (string? cursor, int? limit, ICurrentPrincipalAccessor accessor, DirectoryService service, CancellationToken ct) =>
            AclEndpoints.Respond(await service.ListSharedWithMeAsync(accessor.Current!, cursor, limit, ct),
                v => Results.Ok(new SharedPageResponse(
                    v.Items.Select(i => new SharedItemResponse(i.NodeId, i.SpaceId, i.Name, i.Kind, new SharedViaResponse(i.Via.Type, i.Via.Id, i.Via.Name), i.Actions)).ToList(),
                    v.NextCursor))))
            .RequireInteractiveSession("me.shared");

        return routes;
    }
}
