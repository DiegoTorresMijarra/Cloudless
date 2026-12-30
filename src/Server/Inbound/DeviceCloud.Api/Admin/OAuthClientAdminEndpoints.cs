using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Admin;

/// <summary>Third-party OAuth clients, registered by hand (identity.md 6.8). Only the Superadmin with an interactive Session.</summary>
public static class OAuthClientAdminEndpoints
{
    public static IEndpointRouteBuilder MapOAuthClientAdminEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/admin/oauth-clients", async (OAuthClientRequest request, ICurrentPrincipalAccessor accessor,
            RegisterOAuthClient useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!, request.DisplayName, request.RedirectUris, request.AllowedScopes,
                Address(http), ct);
            return result.ErrorCode is { } code
                ? ProblemResults.From(code)
                : Results.Created($"/api/admin/oauth-clients/{result.ClientId}", new { clientId = result.ClientId });
        }).RequireSuperadmin("oauth_client.register");

        routes.MapGet("/api/admin/oauth-clients", async (ICurrentPrincipalAccessor accessor, ListOAuthClients useCase,
            HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!, Address(http), ct);
            return result.ErrorCode is { } code ? ProblemResults.From(code) : Results.Ok(result.Clients);
        }).RequireSuperadmin("oauth_client.list");

        routes.MapPatch("/api/admin/oauth-clients/{clientId}", async (string clientId, OAuthClientRequest request,
            ICurrentPrincipalAccessor accessor, UpdateOAuthClient useCase, HttpContext http, CancellationToken ct) =>
        {
            var error = await useCase.ExecuteAsync(accessor.Current!, clientId, request.DisplayName, request.RedirectUris,
                request.AllowedScopes, Address(http), ct);
            return error is null ? Results.NoContent() : ProblemResults.From(error);
        }).RequireSuperadmin("oauth_client.update");

        routes.MapPost("/api/admin/oauth-clients/{clientId}/disable", async (string clientId, ICurrentPrincipalAccessor accessor,
            DisableOAuthClient useCase, HttpContext http, CancellationToken ct) =>
        {
            var error = await useCase.ExecuteAsync(accessor.Current!, clientId, Address(http), ct);
            return error is null ? Results.NoContent() : ProblemResults.From(error);
        }).RequireSuperadmin("oauth_client.disable");

        return routes;
    }

    private static string? Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}

public sealed record OAuthClientRequest(string? DisplayName, IReadOnlyList<string>? RedirectUris, IReadOnlyList<string>? AllowedScopes);
