using DeviceCloud.Api.Setup;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Domain.Errors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Api.Admin;

/// <summary>The token travels in the body of a POST, never in a URL, so it does not reach logs or <c>Referer</c> (identity.md 6.3).</summary>
public sealed record InspectInvitationRequest(string? Token);

public sealed record InvitationInfoResponse(string UserName, string DisplayName, string Purpose, DateTimeOffset ExpiresAt);

public sealed record AcceptInvitationRequest(string? Token, string? Password);

public static class InvitationEndpoints
{
    public static IEndpointRouteBuilder MapInvitationEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/invitations/inspect", async (InspectInvitationRequest request, InspectInvitation useCase, CancellationToken ct) =>
        {
            var info = await useCase.ExecuteAsync(request.Token, ct);
            return info is null
                ? ProblemResults.From(IdentityErrorCodes.InvitationInvalid)
                : Results.Ok(new InvitationInfoResponse(info.UserName, info.DisplayName, info.Purpose, info.ExpiresAt));
        }).AllowAnonymous().RequireRateLimiting(RateLimiting.InvitationsPolicy);

        routes.MapPost("/api/invitations/accept", async (AcceptInvitationRequest request, AcceptInvitation useCase, HttpContext http, CancellationToken ct) =>
        {
            var result = await useCase.ExecuteAsync(request.Token, request.Password, http.Connection.RemoteIpAddress?.ToString(), ct);
            return result.Succeeded ? Results.NoContent() : ProblemResults.From(result.ErrorCode, reasons: result.Reasons);
        }).AllowAnonymous().RequireRateLimiting(RateLimiting.InvitationsPolicy);

        return routes;
    }
}
