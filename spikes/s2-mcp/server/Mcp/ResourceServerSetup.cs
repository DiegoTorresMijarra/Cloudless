using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;
using OpenIddict.Abstractions;
using OpenIddict.Validation;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace S2.McpServer.Mcp;

/// <summary>/mcp as an OAuth resource server: audience per public URL, dc.mcp scope and RFC 9728 metadata.</summary>
public static class ResourceServerSetup
{
    public const string McpPolicy = "mcp";
    public const string DeletePolicy = "s2.delete";

    public static void AddSpikeResourceServer(this IServiceCollection services, SpikeSettings settings)
    {
        services.AddOpenIddict().AddValidation(options =>
        {
            options.UseLocalServer();
            options.UseAspNetCore();
            options.AddEventHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>(handler =>
                handler.UseInlineHandler(context =>
                {
                    var request = context.Transaction.GetHttpRequest();
                    if (request is not null
                        && context.AccessTokenPrincipal is { } principal
                        && !principal.HasAudience(settings.PublicUrlOf(request) + "/mcp"))
                    {
                        context.Reject(Errors.InvalidToken, "The token was not issued for this resource.");
                    }

                    return default;
                }).SetOrder(int.MaxValue - 100_000));
        });

        services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = McpAuthenticationDefaults.AuthenticationScheme;
                options.DefaultForbidScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
            })
            .AddMcp(options => options.Events.OnResourceMetadataRequest = context =>
            {
                // The SDK also answers the root well-known path; mcp.md §3.3 wants no alias there.
                if (context.HttpContext.Request.Path != "/.well-known/oauth-protected-resource/mcp")
                {
                    context.SkipHandler();
                    return Task.CompletedTask;
                }

                var publicUrl = settings.PublicUrlOf(context.HttpContext.Request);
                context.ResourceMetadata = new ProtectedResourceMetadata
                {
                    Resource = publicUrl + "/mcp",
                    // With the slash: it must equal the "issuer" OpenIddict publishes, or the SDK client gives up.
                    AuthorizationServers = { publicUrl + "/" },
                    ScopesSupported = [SpikeSettings.McpScope, SpikeSettings.DeleteScope, Scopes.OfflineAccess],
                    BearerMethodsSupported = ["header"],
                    ResourceName = "Device Cloud",
                };
                return Task.CompletedTask;
            });

        services.AddAuthorizationBuilder().AddPolicy(McpPolicy, policy => policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => context.User.HasScope(SpikeSettings.McpScope)))
            .AddPolicy(DeletePolicy, policy => policy
                .RequireAssertion(context => context.User.HasScope(SpikeSettings.DeleteScope)));
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, LoggingAuthorizationResultHandler>();
    }

    private sealed class LoggingAuthorizationResultHandler(ILogger<LoggingAuthorizationResultHandler> logger)
        : IAuthorizationMiddlewareResultHandler
    {
        private readonly AuthorizationMiddlewareResultHandler fallback = new();

        public Task HandleAsync(
            RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (!authorizeResult.Succeeded)
            {
                var reason = authorizeResult.Forbidden ? "insufficient_scope"
                    : context.Request.Headers.Authorization.Count == 0 ? "missing_token"
                    : "invalid_token";
                logger.LogWarning(
                    "MCP request rejected: {Reason} on {Path} client {ClientId}",
                    reason,
                    context.Request.Path,
                    context.User.FindFirst(Claims.ClientId)?.Value);
            }

            return fallback.HandleAsync(next, context, policy, authorizeResult);
        }
    }
}
