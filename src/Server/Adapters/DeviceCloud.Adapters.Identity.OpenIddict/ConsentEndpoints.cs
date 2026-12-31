using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// The API of the consent screen (identity.md 10.7). It only accepts the login cookie, the same credential as
/// <c>/connect/authorize</c>: an access token or a Token cannot approve a client. The POST also needs the antiforgery header, which
/// a cross-site form cannot send.
/// </summary>
internal static class ConsentEndpoints
{
    public const string AntiforgeryHeader = "X-DC-Antiforgery";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/auth/consent/{requestId}", async (string requestId, HttpContext http, IIdentityGrantService grants,
            DescribeConsent describe) =>
        {
            if (await SignedInAsync(http, grants) is not { } user)
                return Results.Unauthorized();
            var result = await describe.ExecuteAsync(user.UserId, user.SecurityStamp, requestId, http.RequestAborted);
            if (result.ErrorCode is { } code)
                return Problem(StatusCodes.Status404NotFound, code);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { client = result.Client, scopes = result.Scopes, user = result.User, existingGrant = result.ExistingGrant, resource = result.Resource },
                OmitNulls);
        });

        endpoints.MapPost("/api/auth/consent", async (ConsentAnswer? answer, HttpContext http, IIdentityGrantService grants,
            GrantConsent grant) =>
        {
            if (await SignedInAsync(http, grants) is not { } user)
                return Results.Unauthorized();
            if (!http.Request.Headers.ContainsKey(AntiforgeryHeader) || answer?.Approve is not { } approve)
                return Problem(StatusCodes.Status400BadRequest, IdentityErrorCodes.ConsentRequestInvalid);
            var scope = new ConsentScope(answer.ScopeNodeIds, answer.ScopeActions, answer.RequireOutOfBandApproval, answer.IfMatch);
            var result = await grant.ExecuteAsync(user.UserId, user.SecurityStamp, answer.RequestId, approve, scope,
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            if (result.ErrorCode is { } code)
                return Problem(StatusOf(code), code, result.NodeId);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { redirectUri = http.Request.PathBase + result.RedirectUri });
        });
    }

    private static async Task<SessionSubject?> SignedInAsync(HttpContext http, IIdentityGrantService grants)
    {
        var cookie = await http.AuthenticateAsync(IdentityAuthentication.LoginCookieScheme);
        if (!cookie.Succeeded || cookie.Principal is null
            || !SessionClaims.TryReadSubject(cookie.Principal, FirstPartyClients.Pwa, out var read))
            return null;
        var subject = read with
        {
            Kind = SessionKind.Pwa,
            DeviceId = null,
            Session = null,
            CredentialVersion = cookie.Principal.FindFirst(IdentityClaims.CredentialVersion)?.Value ?? "",
        };
        return await grants.ValidateSessionAsync(subject, http.RequestAborted) is GrantDecision.Granted granted ? granted.Subject : null;
    }

    private static readonly JsonSerializerOptions OmitNulls =
        new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static int StatusOf(string code) => code switch
    {
        IdentityErrorCodes.NodeNotFound => StatusCodes.Status404NotFound,
        IdentityErrorCodes.NodeActionDenied => StatusCodes.Status403Forbidden,
        IdentityErrorCodes.GrantVersionMismatch => StatusCodes.Status412PreconditionFailed,
        _ => StatusCodes.Status400BadRequest,
    };

    private static IResult Problem(int status, string code, Guid? nodeId = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (nodeId is not null)
            extensions["nodeId"] = nodeId;
        return Results.Problem(statusCode: status, title: code, extensions: extensions);
    }

    internal sealed record ConsentAnswer(string? RequestId, bool? Approve, IReadOnlyList<string>? ScopeNodeIds = null,
        IReadOnlyList<string>? ScopeActions = null, bool? RequireOutOfBandApproval = null, int? IfMatch = null);
}
