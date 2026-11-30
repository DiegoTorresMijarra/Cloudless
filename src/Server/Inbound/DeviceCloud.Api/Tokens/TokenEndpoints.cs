using DeviceCloud.Api.Admin;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Tokens;

/// <summary>Body of <c>POST /api/tokens</c> (identity.md 10.6). <c>Kind</c> is <c>api_key</c> or <c>ai</c>; the Node ids are strings so that a malformed one is <c>invalid_scope</c>.</summary>
public sealed record IssueTokenRequest(string? Name, string? Kind, IReadOnlyList<string>? ScopeNodeIds, IReadOnlyList<string>? ScopeActions, DateTimeOffset? ExpiresAt);

/// <summary>The issued Token. <c>Token</c> is the complete secret: it exists only in this response.</summary>
public sealed record IssueTokenResponse(Guid Id, string Name, string Kind, string Prefix, string Token, IReadOnlyList<Guid> ScopeNodeIds,
    IReadOnlyList<string> ScopeActions, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public static class TokenEndpoints
{
    public static IEndpointRouteBuilder MapTokenEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/tokens", async (IssueTokenRequest request, ICurrentPrincipalAccessor accessor, IssueToken useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(new IssueTokenCommand(accessor.Current!.UserId, request.Name, request.Kind, request.ScopeNodeIds,
                request.ScopeActions, request.ExpiresAt, http.Connection.RemoteIpAddress?.ToString()), ct);
            if (!result.Succeeded)
                return ProblemResults.From(result.ErrorCode);

            var t = result.Token!;
            http.Response.Headers.CacheControl = "no-store"; // the only response that carries the secret
            return Results.Created($"/api/tokens/{t.Id}", new IssueTokenResponse(t.Id, t.Name, t.Kind, t.Prefix, t.Secret, t.ScopeNodeIds, t.ScopeActions,
                t.CreatedAt, t.ExpiresAt));
        }).RequireInteractiveSession("token.issue");

        return routes;
    }
}
