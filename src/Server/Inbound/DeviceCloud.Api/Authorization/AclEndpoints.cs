using DeviceCloud.Identity.Contracts;
using DeviceCloud.Api.Security;
using DeviceCloud.Api.Storage;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Identity.Application.Login;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Authorization;

public sealed record AceRequest(IReadOnlyList<string>? Allow, IReadOnlyList<string>? Deny);

public sealed record InheritanceRequest(bool? Inherit);

public sealed record AceVersionResponse(long Version);

public sealed record AclTemplateResponse(string Name, IReadOnlyList<string> Actions);

public sealed record AclPrincipalResponse(string Type, Guid Id, string? Name);

public sealed record AclEntryResponse(AclPrincipalResponse Principal, IReadOnlyList<string> Allow, IReadOnlyList<string> Deny);

public sealed record InheritedAclResponse(Guid? NodeId, string? Name, IReadOnlyList<AclEntryResponse> Entries);

public sealed record NodeAclResponse(
    Guid NodeId, long Version, bool InheritanceCut, IReadOnlyList<AclEntryResponse> Entries, IReadOnlyList<InheritedAclResponse> Inherited, Guid? InheritanceStopsAt);

public sealed record ExplainedActionResponse(string Action, bool Allowed, string Reason);

public sealed record PermissionExplanationResponse(
    Guid NodeId, AclPrincipalResponse Principal, string Basis, bool InheritanceCut, Guid? InheritanceCutAt, Guid? DecidingNodeId, string? DecidedBy,
    IReadOnlyList<AclEntryResponse> DecidingEntries, IReadOnlyList<ExplainedActionResponse> Actions);

public sealed record MyPermissionsResponse(IReadOnlyList<string> Actions);

/// <summary>Endpoints of the ACL of a Node (authorization.md 10.1, issue 0084). They only call <see cref="AclService"/>.</summary>
public static class AclEndpoints
{
    public static IEndpointRouteBuilder MapAclEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/acl/templates", (ICurrentPrincipalAccessor accessor, AclService service) =>
            Results.Ok(service.ListAclTemplates(accessor.Current!).Select(t => new AclTemplateResponse(t.Name, t.Actions)).ToList()))
            .RequireInteractiveSession("acl.templates");

        routes.MapGet("/api/nodes/{id:guid}/acl", async (Guid id, HttpContext http, ICurrentPrincipalAccessor accessor, AclService service, CancellationToken ct) =>
            Respond(await service.GetNodeAclAsync(accessor.Current!, id, ct), v =>
            {
                SetETag(http, v.Version);
                return Results.Ok(new NodeAclResponse(v.NodeId, v.Version, v.InheritanceCut, v.Entries.Select(ToResponse).ToList(),
                    v.Inherited.Select(i => new InheritedAclResponse(i.NodeId, i.Name, i.Entries.Select(ToResponse).ToList())).ToList(), v.InheritanceStopsAt));
            }))
            .RequireInteractiveSession("acl.get").HideUnreadable();

        routes.MapPut("/api/nodes/{id:guid}/acl/entries/{principalType}/{principalId:guid}",
            async (Guid id, string principalType, Guid principalId, AceRequest? body, HttpContext http, ICurrentPrincipalAccessor accessor, AclService service, CancellationToken ct) =>
                Respond(await service.SetAceAsync(accessor.Current!, id, principalType, principalId, body?.Allow ?? [], body?.Deny ?? [], IfMatch(http), ct), v =>
                {
                    SetETag(http, v.Version);
                    return Results.Json(new AceVersionResponse(v.Version), statusCode: v.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK);
                }))
            .RequireInteractiveSession("acl.set_ace").HideUnreadable();

        routes.MapDelete("/api/nodes/{id:guid}/acl/entries/{principalType}/{principalId:guid}",
            async (Guid id, string principalType, Guid principalId, HttpContext http, ICurrentPrincipalAccessor accessor, AclService service, CancellationToken ct) =>
                Respond(await service.RemoveAceAsync(accessor.Current!, id, principalType, principalId, IfMatch(http), ct), v =>
                {
                    SetETag(http, v.Version);
                    return Results.Ok(new AceVersionResponse(v.Version));
                }))
            .RequireInteractiveSession("acl.remove_ace").HideUnreadable();

        routes.MapPut("/api/nodes/{id:guid}/acl/inheritance",
            async (Guid id, InheritanceRequest? body, HttpContext http, ICurrentPrincipalAccessor accessor, AclService service, CancellationToken ct) =>
                body?.Inherit is not { } inherit
                    ? Problem(InvalidRequest, null)
                    : Respond(await service.SetInheritanceAsync(accessor.Current!, id, inherit, IfMatch(http), ct), v =>
                    {
                        if (v > 0)
                            SetETag(http, v);
                        return Results.NoContent();
                    }))
            .RequireInteractiveSession("acl.set_inheritance").HideUnreadable();

        routes.MapGet("/api/nodes/{id:guid}/permissions",
            async (Guid id, string? principalType, Guid? principalId, ICurrentPrincipalAccessor accessor, AclService service, CancellationToken ct) =>
                Respond(await service.ExplainPermissionsAsync(accessor.Current!, id, principalType, principalId, ct), v =>
                    Results.Ok(new PermissionExplanationResponse(v.NodeId, new AclPrincipalResponse(v.Principal.Type, v.Principal.Id, v.Principal.Name), v.Basis,
                        v.InheritanceCut, v.InheritanceCutAt, v.DecidingNodeId, v.DecidedBy, v.DecidingEntries.Select(ToResponse).ToList(),
                        v.Actions.Select(a => new ExplainedActionResponse(a.Action, a.Allowed, a.Reason)).ToList()))))
            .RequireInteractiveSession("acl.explain").HideUnreadable();

        // Any principal may ask what it can do itself: a Token and a Device get their own filtered answer.
        routes.MapGet("/api/nodes/{id:guid}/permissions/mine",
            async (Guid id, ICurrentPrincipalAccessor accessor, AclService service, CancellationToken ct) =>
                // Without any permission the answer is that of an unknown Node, never an empty list (Q90, authorization.md §14.2 bis).
                Respond(await service.GetMyPermissionsAsync(accessor.Current!, id, ct), v =>
                    v.Count == 0 ? Problem(AclErrors.NodeNotFound, null) : Results.Ok(new MyPermissionsResponse(v))))
            .RequireCurrentPrincipal().HideUnreadable();

        return routes;
    }

    private const string InvalidRequest = "invalid_request";

    private static AclEntryResponse ToResponse(AclEntryView e) =>
        new(new AclPrincipalResponse(e.PrincipalType, e.PrincipalId, e.PrincipalName), e.Allow, e.Deny);

    /// <summary>The expected version of the ACL from <c>If-Match</c>: null when absent or <c>*</c>; -1 (never equal to a version) when it cannot be read.</summary>
    private static long? IfMatch(HttpContext http)
    {
        if (!http.Request.Headers.TryGetValue("If-Match", out var values) || values.Count == 0)
            return null;
        var raw = values.ToString().Trim();
        if (raw == "*")
            return null;
        if (raw.StartsWith("W/", StringComparison.Ordinal))
            raw = raw[2..];
        return long.TryParse(raw.Trim('"'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version) ? version : -1;
    }

    private static void SetETag(HttpContext http, long version) => http.Response.Headers.ETag = $"\"{version}\"";

    internal static IResult Respond<T>(AclResult<T> result, Func<T, IResult> ok) =>
        result.Succeeded ? ok(result.Value!) : Problem(result.Error!, result.ExcessActions);

    private static IResult Problem(string code, IReadOnlyList<string>? excess)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (excess is not null)
            extensions["excessActions"] = excess;
        return Results.Problem(statusCode: StatusOf(code), title: code, extensions: extensions);
    }

    internal static int StatusOf(string code) => code switch
    {
        AclErrors.NodeActionDenied or AclErrors.ShareExceedsOwnPermissions or AclErrors.AceAffectsSelf or AclErrors.SessionKindNotAllowed => StatusCodes.Status403Forbidden,
        AclErrors.AclVersionMismatch => StatusCodes.Status412PreconditionFailed,
        AclErrors.NodeNotFound or AclErrors.PrincipalNotFound or AclErrors.AceNotFound => StatusCodes.Status404NotFound,
        AclErrors.PrincipalNotActive or AclErrors.NodeInTrash or AclErrors.SpaceDeleting or AclErrors.AclTooLarge => StatusCodes.Status409Conflict,
        AclErrors.NotAFolder or AclErrors.InheritanceNotApplicable or InvalidRequest => StatusCodes.Status400BadRequest,
        _ => StatusCodes.Status400BadRequest, // invalid_action, invalid_principal_type, empty_ace, conflicting_flags
    };
}
