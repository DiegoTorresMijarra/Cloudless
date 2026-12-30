using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Tokens;

/// <summary>Body of <c>PUT /api/me/connections/{grantId}</c>. The Node ids are strings so that a malformed one is <c>invalid_scope</c>.</summary>
public sealed record UpdateConnectionRequest(IReadOnlyList<string>? ScopeNodeIds, IReadOnlyList<string>? ScopeActions,
    bool? RequireOutOfBandApproval);

/// <summary>The AI connections of the signed-in user (identity.md 15.5).</summary>
public static class ConnectionEndpoints
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static IEndpointRouteBuilder MapConnectionEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/me/connections", async (ICurrentPrincipalAccessor accessor, ListConnections useCase, CancellationToken ct) =>
            Results.Json(await useCase.ExecuteAsync(new UserId(accessor.Current!.UserId), ct), Json))
            .RequireInteractiveSession("connection.list");

        routes.MapPut("/api/me/connections/{grantId:guid}", async (Guid grantId, UpdateConnectionRequest request,
            ICurrentPrincipalAccessor accessor, UpdateConnection useCase, HttpContext http, CancellationToken ct) =>
        {
            var scope = new ConsentScope(request.ScopeNodeIds, request.ScopeActions, request.RequireOutOfBandApproval, IfMatch(http));
            var result = await useCase.ExecuteAsync(new UserId(accessor.Current!.UserId), grantId, scope,
                http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.ErrorCode is { } code ? Problem(code, result.NodeId) : Results.Ok(new { version = result.Version });
        }).RequireInteractiveSession("connection.update");

        routes.MapDelete("/api/me/connections/{grantId:guid}", async (Guid grantId, ICurrentPrincipalAccessor accessor,
            RevokeConnection useCase, HttpContext http, CancellationToken ct) =>
        {
            var code = await useCase.ExecuteAsync(new UserId(accessor.Current!.UserId), grantId,
                http.Connection.RemoteIpAddress?.ToString(), ct);
            return code is null ? Results.NoContent() : Problem(code, nodeId: null);
        }).RequireInteractiveSession("connection.revoke");

        return routes;
    }

    /// <summary>The version from <c>If-Match</c>: null when absent or <c>*</c>; -1 (never a version) when it cannot be read.</summary>
    private static int? IfMatch(HttpContext http)
    {
        var raw = http.Request.Headers.IfMatch.ToString().Trim();
        if (raw.Length == 0 || raw == "*") return null;
        if (raw.StartsWith("W/", StringComparison.Ordinal)) raw = raw[2..];
        return int.TryParse(raw.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : -1;
    }

    private static IResult Problem(string code, Guid? nodeId)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (nodeId is not null) extensions["nodeId"] = nodeId;
        return Results.Problem(statusCode: StatusOf(code), title: code, extensions: extensions);
    }

    private static int StatusOf(string code) => code switch
    {
        IdentityErrorCodes.GrantNotFound or IdentityErrorCodes.NodeNotFound => StatusCodes.Status404NotFound,
        IdentityErrorCodes.NodeActionDenied => StatusCodes.Status403Forbidden,
        IdentityErrorCodes.GrantVersionMismatch => StatusCodes.Status412PreconditionFailed,
        IdentityErrorCodes.GrantVersionRequired => StatusCodes.Status428PreconditionRequired,
        _ => StatusCodes.Status400BadRequest,
    };
}
