using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Admin;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Tokens;

/// <summary>Body of <c>POST /api/tokens</c> (identity.md 10.6). <c>Kind</c> is <c>api_key</c> or <c>ai</c>; the Node ids are strings so that a malformed one is <c>invalid_scope</c>.</summary>
public sealed record IssueTokenRequest(string? Name, string? Kind, IReadOnlyList<string>? ScopeNodeIds, IReadOnlyList<string>? ScopeActions, DateTimeOffset? ExpiresAt,
    bool? RequireOutOfBandApproval = null);

/// <summary>Body of <c>PATCH /api/tokens/{id}</c>. A missing flag means the restrictive value.</summary>
public sealed record UpdateTokenRequest(bool? RequireOutOfBandApproval);

/// <summary>The issued Token. <c>Token</c> is the complete secret: it exists only in this response.</summary>
public sealed record IssueTokenResponse(Guid Id, string Name, string Kind, string Prefix, string Token, IReadOnlyList<Guid> ScopeNodeIds,
    IReadOnlyList<string> ScopeActions, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>A Token in a listing (<c>GET /api/tokens</c>): no secret and no hash.</summary>
public sealed record TokenSummaryResponse(Guid Id, string Name, string Kind, string Prefix, IReadOnlyList<Guid> ScopeNodeIds, IReadOnlyList<string> ScopeActions,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt, bool RequireOutOfBandApproval);

public static class TokenEndpoints
{
    public static IEndpointRouteBuilder MapTokenEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/tokens", async (IssueTokenRequest request, ICurrentPrincipalAccessor accessor, IssueToken useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(new IssueTokenCommand(accessor.Current!.UserId, request.Name, request.Kind, request.ScopeNodeIds,
                request.ScopeActions, request.ExpiresAt, http.Connection.RemoteIpAddress?.ToString())
                { RequireOutOfBandApproval = request.RequireOutOfBandApproval }, ct);
            if (!result.Succeeded)
                return ProblemResults.From(result.ErrorCode, nodeId: result.NodeId);

            var t = result.Token!;
            http.Response.Headers.CacheControl = "no-store"; // the only response that carries the secret
            return Results.Created($"/api/tokens/{t.Id}", new IssueTokenResponse(t.Id, t.Name, t.Kind, t.Prefix, t.Secret, t.ScopeNodeIds, t.ScopeActions,
                t.CreatedAt, t.ExpiresAt));
        }).RequireInteractiveSession("token.issue");

        routes.MapGet("/api/tokens", async (Guid? ownerId, bool? includeRevoked, ICurrentPrincipalAccessor accessor, ListTokens useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, ownerId, includeRevoked ?? false, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded
                ? Results.Ok(result.Tokens!.Select(t => new TokenSummaryResponse(t.Id, t.Name, t.Kind, t.Prefix, t.ScopeNodeIds, t.ScopeActions, t.CreatedAt,
                    t.ExpiresAt, t.LastUsedAt, t.RevokedAt, t.RequireOutOfBandApproval)))
                : ProblemResults.From(result.ErrorCode);
        }).RequireInteractiveSession("token.list");

        routes.MapPost("/api/tokens/{id:guid}/revoke", async (Guid id, ICurrentPrincipalAccessor accessor, RevokeToken useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireInteractiveSession("token.revoke");

        routes.MapPatch("/api/tokens/{id:guid}", async (Guid id, UpdateTokenRequest request, ICurrentPrincipalAccessor accessor, UpdateToken useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(accessor.Current!.UserId, id, request.RequireOutOfBandApproval ?? true,
                http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode);
        }).RequireInteractiveSession("token.update");

        return routes;
    }
}
