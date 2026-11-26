using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>
/// Passthrough endpoints. The rules live in <c>IIdentityGrantService</c> (issues 0023, 0024 and 0028); until those arrive the
/// adapter only translates: no grant is issued from here.
/// </summary>
internal static class OidcEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods("/connect/authorize", ["GET", "POST"], Authorize);
        endpoints.MapPost("/connect/token", Token);
        endpoints.MapMethods("/connect/userinfo", ["GET", "POST"], (Delegate)UserInfo);
    }

    // Placeholder until 0023 (login and consent screens of the PWA): a valid request goes to the login page, no code is issued.
    private static IResult Authorize() => Results.Redirect("/login");

    // Placeholder until 0024 and 0028: the authorization_code, refresh_token and link code grants are not implemented yet.
    private static IResult Token() => Error(Errors.UnsupportedGrantType, "The grant type is not supported yet.");

    private static async Task<IResult> UserInfo(HttpContext http)
    {
        var result = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (!result.Succeeded || result.Principal is null)
            return Results.Challenge(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

        return Results.Ok(new Dictionary<string, object?>
        {
            [Claims.Subject] = result.Principal.GetClaim(Claims.Subject),
            ["dc_role"] = result.Principal.GetClaim("dc_role"),
        });
    }

    private static IResult Error(string error, string description) =>
        Results.Forbid(
            new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
            }),
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}
