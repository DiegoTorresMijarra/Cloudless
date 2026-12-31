using System.Collections.Immutable;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace S2.McpServer.OAuth;

public static class OAuthEndpoints
{
    private const string Subject = "spike-user";

    public static void MapAuthorizationServerEndpoints(this WebApplication app)
    {
        app.MapMethods("/connect/authorize", ["GET", "POST"], (Delegate)AuthorizeAsync);
        app.MapPost("/connect/token", (Delegate)TokenAsync);
    }

    public static void MapClientRegistrationEndpoint(this WebApplication app) =>
        app.MapPost("/spike/clients", async (
            HttpRequest request, ClientRegistration registration, ClientRegistry registry, SpikeSettings settings) =>
        {
            if (!settings.IsPassword(request.Headers["X-Spike-Password"]))
            {
                return Results.Unauthorized();
            }

            var client = await registry.RegisterAsync(registration, request.HttpContext.RequestAborted);
            return client is null ? Results.BadRequest() : Results.Ok(client);
        });

    /// <summary>One fake user; approving the consent form with the spike password is the login.</summary>
    private static async Task<IResult> AuthorizeAsync(
        HttpContext context, SpikeSettings settings, IOpenIddictApplicationManager applications)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        if (request.GetScopes().Contains(SpikeSettings.McpScope) && request.GetResources().Length == 0)
        {
            return InvalidTarget("The resource parameter is required with the dc.mcp scope.");
        }

        var form = context.Request.HasFormContentType ? await context.Request.ReadFormAsync() : null;
        if (form?["consent"].ToString() == "deny")
        {
            return Forbid(Errors.AccessDenied, "The user denied the request.");
        }

        if (form?["consent"].ToString() != "allow" || !settings.IsPassword(form["consent_password"].ToString()))
        {
            var application = await applications.FindByClientIdAsync(request.ClientId!);
            var name = await applications.GetDisplayNameAsync(application!);
            return Results.Content(ConsentPage(name, request), "text/html; charset=utf-8");
        }

        var identity = new ClaimsIdentity(
            OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, Subject);
        // Lets whoever consents try a client without the delete permission.
        identity.SetScopes(form["deny_delete"].ToString() == "on"
            ? request.GetScopes().Remove(SpikeSettings.DeleteScope)
            : request.GetScopes());
        identity.SetResources(request.GetResources());
        identity.SetDestinations(_ => [Destinations.AccessToken]);
        return Results.SignIn(
            new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> TokenAsync(HttpContext context)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = result.Principal ?? throw new InvalidOperationException("No grant to exchange.");
        // Required when exchanging the code. A refresh without it keeps the audience already granted.
        if (request.IsAuthorizationCodeGrantType()
            && principal.HasScope(SpikeSettings.McpScope) && request.GetResources().Length == 0)
        {
            return InvalidTarget("The resource parameter is required with the dc.mcp scope.");
        }

        // OpenIddict 7.9.0 does not compare this parameter with the resources that were authorized.
        if (request.GetResources().Except(principal.GetResources()).Any())
        {
            return InvalidTarget("The resource was not authorized by this grant.");
        }

        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static IResult InvalidTarget(string description) => Forbid(Errors.InvalidTarget, description);

    private static IResult Forbid(string error, string description) => Results.Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }),
        [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    private static string ConsentPage(string? client, OpenIddictRequest request)
    {
        var html = HtmlEncoder.Default;
        var page = new StringBuilder("<!doctype html><html lang=\"es\"><meta charset=\"utf-8\"><title>Spike S2</title>")
            .Append("<h1>Autorizar cliente MCP</h1><p>Cliente: ").Append(html.Encode(client ?? "sin nombre"))
            // The name is whatever a metadata document says; the identifier is what tells clients apart.
            .Append("</p><p>Identificador: ").Append(html.Encode(request.ClientId ?? ""))
            .Append("</p><p>Redirección: ").Append(html.Encode(request.RedirectUri ?? ""))
            .Append("</p><p>Permisos: ").Append(html.Encode(request.Scope ?? ""))
            .Append("</p><form method=\"post\" action=\"/connect/authorize\">");
        foreach (var (name, parameter) in request.GetParameters())
        {
            if (name is not ("consent" or "consent_password" or "deny_delete"))
            {
                foreach (var value in (ImmutableArray<string?>?)parameter ?? [])
                {
                    page.Append("<input type=\"hidden\" name=\"").Append(html.Encode(name))
                        .Append("\" value=\"").Append(html.Encode(value ?? "")).Append("\">");
                }
            }
        }

        if (request.GetScopes().Contains(SpikeSettings.DeleteScope))
        {
            page.Append("<p><label><input type=\"checkbox\" name=\"deny_delete\"> No conceder el permiso de borrado")
                .Append("</label></p>");
        }

        return page.Append("<label>Contraseña del spike <input type=\"password\" name=\"consent_password\"></label>")
            .Append("<button name=\"consent\" value=\"allow\">Autorizar</button>")
            .Append("<button name=\"consent\" value=\"deny\">Denegar</button></form></html>")
            .ToString();
    }
}
