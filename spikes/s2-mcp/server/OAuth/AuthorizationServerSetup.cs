using Microsoft.EntityFrameworkCore;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace S2.McpServer.OAuth;

public sealed class OAuthDbContext(DbContextOptions<OAuthDbContext> options) : DbContext(options);

public static class AuthorizationServerSetup
{
    public static void AddSpikeAuthorizationServer(this IServiceCollection services, SpikeSettings settings)
    {
        services.AddDbContext<OAuthDbContext>(options =>
        {
            options.UseSqlite($"Data Source={settings.DatabasePath}");
            options.UseOpenIddict();
        });
        services.AddSingleton<IClientMetadataFetcher, HttpClientMetadataFetcher>();
        services.AddScoped<ClientRegistry>();

        services.AddOpenIddict()
            .AddCore(options => options.UseEntityFrameworkCore().UseDbContext<OAuthDbContext>())
            .AddServer(options =>
            {
                options.SetAuthorizationEndpointUris("/connect/authorize")
                    .SetTokenEndpointUris("/connect/token");
                options.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow();
                options.RequireProofKeyForCodeExchange();
                if (settings.AccessTokenMinutes is { } minutes)
                {
                    options.SetAccessTokenLifetime(TimeSpan.FromMinutes(minutes));
                }

                options.Configure(server => server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));
                // private_key_jwt is enabled by default and not offered here.
                options.Configure(server => server.ClientAuthenticationMethods.Remove(ClientAuthenticationMethods.PrivateKeyJwt));
                options.RegisterScopes(SpikeSettings.McpScope, SpikeSettings.OtherScope, SpikeSettings.DeleteScope, Scopes.OfflineAccess);
                options.RegisterResources(settings.Resources.ToArray());

                // New keys on every start: nothing to keep in the repository. Unencrypted access
                // tokens only so that the tests (and whoever runs the spike) can read the audience.
                options.AddEphemeralEncryptionKey().AddEphemeralSigningKey().DisableAccessTokenEncryption();

                options.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .DisableTransportSecurityRequirement();

                options.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(handler =>
                    handler.UseInlineHandler(context =>
                    {
                        // OpenIddict omits "none" although it accepts public clients.
                        context.TokenEndpointAuthenticationMethods.Add(ClientAuthenticationMethods.None);
                        context.Metadata["resource_indicators_supported"] = true;
                        context.Metadata["client_id_metadata_document_supported"] = settings.ClientIdMetadataDocuments;
                        return default;
                    }));

                if (settings.ClientIdMetadataDocuments)
                {
                    options.AddEventHandler(ClientIdMetadataDocumentHandler.Descriptor);
                }
            });
    }

    public static async Task CreateSpikeDatabaseAsync(this IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OAuthDbContext>().Database.EnsureCreatedAsync();
    }
}
