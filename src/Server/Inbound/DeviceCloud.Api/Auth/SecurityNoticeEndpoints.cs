using DeviceCloud.Api.Admin;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.SecurityNotices;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Auth;

/// <summary>The security notices of the signed-in user (identity.md 12.1, issue 0151). Interactive Sessions only.</summary>
internal static class SecurityNoticeEndpoints
{
    public static void MapSecurityNotices(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/me/security-notices", async (ICurrentPrincipalAccessor accessor, ListSecurityNotices useCase, CancellationToken ct) =>
            Results.Ok(await useCase.ExecuteAsync(accessor.Current!.UserId, ct)))
            .RequireInteractiveSession("security_notice.list");

        routes.MapPost("/api/me/security-notices/{id:guid}/acknowledge",
            async (Guid id, ICurrentPrincipalAccessor accessor, AcknowledgeSecurityNotice useCase, HttpContext http, CancellationToken ct) =>
            {
                var principal = accessor.Current!;
                var error = await useCase.ExecuteAsync(principal.UserId, principal.SessionId, id, http.Connection.RemoteIpAddress?.ToString(), ct);
                return error is null ? Results.NoContent() : ProblemResults.From(error);
            }).RequireInteractiveSession("security_notice.acknowledge");

        routes.MapGet("/api/me/security-activity", async (ICurrentPrincipalAccessor accessor, GetSecurityActivity useCase, CancellationToken ct) =>
            Results.Ok(await useCase.ExecuteAsync(accessor.Current!.UserId, ct)))
            .RequireInteractiveSession("security_activity.read");
    }
}
