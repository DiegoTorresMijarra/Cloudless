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
            return Results.Ok(new { client = result.Client, scopes = result.Scopes });
        });

        endpoints.MapPost("/api/auth/consent", async (ConsentAnswer? answer, HttpContext http, IIdentityGrantService grants,
            GrantConsent grant) =>
        {
            if (await SignedInAsync(http, grants) is not { } user)
                return Results.Unauthorized();
            if (!http.Request.Headers.ContainsKey(AntiforgeryHeader) || answer?.Approve is not { } approve)
                return Problem(StatusCodes.Status400BadRequest, IdentityErrorCodes.ConsentRequestInvalid);
            var result = await grant.ExecuteAsync(user.UserId, user.SecurityStamp, answer.RequestId, approve, http.RequestAborted);
            if (result.ErrorCode is { } code)
                return Problem(StatusCodes.Status400BadRequest, code);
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

    private static IResult Problem(int status, string code) =>
        Results.Problem(statusCode: status, title: code, extensions: new Dictionary<string, object?> { ["code"] = code });

    internal sealed record ConsentAnswer(string? RequestId, bool? Approve);
}
