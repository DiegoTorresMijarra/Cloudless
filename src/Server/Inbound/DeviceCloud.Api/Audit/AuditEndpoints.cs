using DeviceCloud.Identity.Contracts;
using System.Text.Json;
using DeviceCloud.Api.Security;
using DeviceCloud.Audit.Application.Queries;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Audit;

public sealed record AuditPrincipalResponse(string Type, Guid? Id, Guid? UserId);

public sealed record AuditEntryResponse(
    Guid Id, DateTimeOffset At, DateTimeOffset LastAt, int RepeatCount, AuditPrincipalResponse Principal, string Action, string Outcome,
    Guid? NodeId, Guid? SpaceId, Guid? TargetId, string? SourceAddress, JsonElement Details);

public sealed record AuditPageResponse(IReadOnlyList<AuditEntryResponse> Items, string? NextCursor)
{
    public static AuditPageResponse From(AuditPage page) => new(page.Items.Select(i => new AuditEntryResponse(
        i.Id, i.At, i.LastAt, i.RepeatCount, new AuditPrincipalResponse(i.PrincipalType, i.PrincipalId, i.PrincipalUserId), i.Action, i.Outcome,
        i.NodeId, i.SpaceId, i.TargetId, i.SourceAddress, ParseDetails(i.DetailsJson))).ToList(), page.NextCursor);

    private static JsonElement ParseDetails(string json)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return doc.RootElement.Clone();
    }
}

/// <summary>Endpoint of the role-scoped audit query (authorization.md 10.4, issue 0090). It only calls <see cref="QueryAudit"/>.</summary>
public static class AuditEndpoints
{
    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/admin/audit", async (HttpContext http, ICurrentPrincipalAccessor accessor, QueryAudit query, CancellationToken ct) =>
        {
            var q = http.Request.Query;
            string? Get(string key) => q.TryGetValue(key, out var v) ? v.ToString() : null;
            var request = new AuditQueryRequest(Get("from"), Get("to"), Get("action"), Get("principalType"), Get("principalId"), Get("nodeId"),
                Get("spaceId"), Get("targetId"), Get("targetCreatedBy"), Get("outcome"), Get("cursor"), Get("limit"), Get("approvalId"));
            var result = await query.ExecuteAsync(accessor.Current!, request, ct);
            return result.Succeeded
                ? Results.Ok(AuditPageResponse.From(result.Page!))
                : Results.Problem(statusCode: StatusOf(result.Error!), title: result.Error, extensions: new Dictionary<string, object?> { ["code"] = result.Error });
        }).RequireInteractiveSession(QueryAudit.Operation);
        return routes;
    }

    internal static int StatusOf(string code) => code switch
    {
        AuditQueryErrors.InsufficientRole or AuditQueryErrors.InteractiveSessionRequired => StatusCodes.Status403Forbidden,
        AuditQueryErrors.InvalidAuditQuery or AuditQueryErrors.InvalidCursor => StatusCodes.Status400BadRequest,
        _ => StatusCodes.Status500InternalServerError,
    };
}
