using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Adapters.Identity.OpenIddict.Certificates;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Validation.AspNetCore;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>Settings of the adapter; the Host fills them from configuration.</summary>
public sealed class OpenIddictIdentityOptions
{
    public string ConnectionString { get; set; } = "";

    /// <summary>Apply the <c>oidc_*</c> migrations, create the server keys and seed the first-party clients at startup.</summary>
    public bool ApplyMigrationsOnStartup { get; set; } = true;

    /// <summary><c>DataProtection:CertificatePath</c>: PFX that encrypts the Data Protection ring (ADR-0046).</summary>
    public string DataProtectionCertificatePath { get; set; } = DataProtectionCertificateLoader.DefaultPath;

    /// <summary><c>DataProtection:PreviousCertificatePaths</c>: certificates that can still decrypt the ring.</summary>
    public IReadOnlyList<string> DataProtectionPreviousCertificatePaths { get; set; } = [];
}

public static class OpenIddictIdentity
{
    /// <summary>Authentication scheme of the access token validation; the Host composes the policy scheme on top of it.</summary>
    public const string ValidationScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;

    public const string ApplicationName = "DeviceCloud";
}

public static class OpenIddictIdentityExtensions
{
    /// <summary>
    /// Registers the authorization server, the validation of access tokens and the Data Protection ring in PostgreSQL
    /// encrypted with the installation certificate. It loads the certificate right away, so a missing or invalid one
    /// throws <see cref="DataProtectionCertificateException"/> before any hosted service runs and before anything uses
    /// Data Protection (ADR-0046). Keys are never regenerated silently.
    /// </summary>
    public static IServiceCollection AddOpenIddictIdentity(this IServiceCollection services, Action<OpenIddictIdentityOptions> configure)
    {
        var options = new OpenIddictIdentityOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("OpenIddictIdentityOptions.ConnectionString is required.");

        var current = DataProtectionCertificateLoader.Load(options.DataProtectionCertificatePath);
        var previous = options.DataProtectionPreviousCertificatePaths.Select(DataProtectionCertificateLoader.Load).ToArray();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(options);

        services.AddDbContext<OidcDbContext>(o => o
            .UseNpgsql(options.ConnectionString, n => n.MigrationsHistoryTable(OidcDbContext.MigrationsHistoryTable, OidcDbContext.Schema))
            .UseOpenIddict<Guid>());

        services.AddDataProtection()
            .SetApplicationName(OpenIddictIdentity.ApplicationName)
            .PersistKeysToDbContext<OidcDbContext>()
            .ProtectKeysWithCertificate(current)
            .UnprotectKeysWithAnyCertificate([current, .. previous]);

        services.AddScoped<IIdentityProvider, OpenIddictIdentityProvider>();
        services.AddSingleton<IConsentTickets, ConsentTickets>();
        services.AddSingleton<OidcServerKeyStore>();
        services.AddSingleton<IConfigureOptions<OpenIddictServerOptions>, ConfigureOpenIddictServer>();

        services.AddOpenIddict()
            .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<OidcDbContext>().ReplaceDefaultEntities<Guid>())
            .AddServer(o =>
            {
                o.SetAuthorizationEndpointUris("/connect/authorize")
                    .SetTokenEndpointUris("/connect/token")
                    .SetRevocationEndpointUris("/connect/revoke")
                    .SetUserInfoEndpointUris("/connect/userinfo");

                // Only Authorization Code with PKCE S256, refresh tokens and the Device link code: no implicit, password or client credentials.
                o.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow().AllowCustomFlow(FirstPartyClients.DeviceLinkGrantType);
                o.RequireProofKeyForCodeExchange();
                o.Configure(options => options.CodeChallengeMethods.Remove(OpenIddictConstants.CodeChallengeMethods.Plain)); // S256 only
                o.RegisterScopes(OpenIddictConstants.Scopes.OpenId, OpenIddictConstants.Scopes.Profile, OpenIddictConstants.Scopes.OfflineAccess, FirstPartyClients.ApiScope, McpResources.Scope);
                // The valid resources are the configured PublicUrls, known at run time: the endpoints compare them (RFC 8707).
                o.DisableResourceValidation();
                o.IgnoreResourcePermissions();
                // Public clients send no credentials; confidential ones a secret. No client has keys to sign a private_key_jwt with.
                o.Configure(options => options.ClientAuthenticationMethods.Remove(OpenIddictConstants.ClientAuthenticationMethods.PrivateKeyJwt));

                o.AddEventHandler(RefuseOtherGrantsOfConfidentialClients.Descriptor);
                o.AddEventHandler(AuditClientAuthenticationFailure.TokenDescriptor);
                o.AddEventHandler(AuditClientAuthenticationFailure.RevocationDescriptor);
                o.AddEventHandler(BurnCodeOnWrongVerifier.Descriptor);
                o.AddEventHandler(FixedMetadataUrls.Descriptor);
                o.AddEventHandler(McpScopeRules.Descriptor);
                o.AddEventHandler(RefreshFamilyLock.Descriptor);
                o.AddEventHandler(RefreshTokenReuseDetection.Descriptor);
                o.AddEventHandler(RefreshFamilySuccessors.Descriptor);
                o.AddEventHandler(RefreshFamilyCommit.Descriptor);
                o.AddEventHandler(RevokeSessionOnTokenRevocation.Descriptor);
                o.AddEventHandler(AttachDeviceIdToTokenResponse.Descriptor);

                // Signing and encryption keys come from ConfigureOpenIddictServer (persisted, protected with Data Protection).
                o.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .EnableUserInfoEndpointPassthrough()
                    // The Host also serves plain HTTP on the LAN (ADR-0018); TLS is the reverse proxy's job when there is one.
                    .DisableTransportSecurityRequirement();
            })
            .AddValidation(o =>
            {
                o.UseLocalServer();
                o.UseAspNetCore();
                // Immediate revocation: the token and its authorization (Session) are checked in the database.
                o.EnableAuthorizationEntryValidation();
                o.EnableTokenEntryValidation();
                o.AddEventHandler(NoteMcpSubject.Descriptor);
                o.AddEventHandler(ValidateMcpAccessToken.Descriptor);
                o.AddEventHandler(ValidateSessionOnAccessToken.Descriptor);
            });

        services.AddSingleton(new DataProtectionCertificates(current, previous));
        // StartingAsync of the check runs before the StartAsync of every hosted service (migrations, keys, HTTP server): a ring
        // that the mounted certificates cannot open, or a database that does not answer, stops the Host before Data Protection
        // is used (0448). Always registered, also with ApplyMigrationsOnStartup=false (final review of E1).
        services.AddHostedService<DataProtectionKeyRingCheck>();
        if (options.ApplyMigrationsOnStartup)
            services.AddHostedService<OidcStartupHostedService>();
        return services;
    }

    /// <summary>
    /// Maps the passthrough endpoints (<c>/connect/authorize</c>, <c>/connect/token</c>, <c>/connect/userinfo</c>).
    /// <paramref name="tokenRateLimitPolicy"/> is the per-address policy of <c>/connect/token</c>, which also protects the public
    /// redemption of a Device link code (issue 0028).
    /// </summary>
    public static IEndpointRouteBuilder MapOpenIddictIdentityEndpoints(this IEndpointRouteBuilder endpoints, string? tokenRateLimitPolicy = null)
    {
        OidcEndpoints.Map(endpoints, tokenRateLimitPolicy);
        return endpoints;
    }
}

/// <summary>Completes the OpenIddict server options with the persisted keys and the token lifetimes of <see cref="IIdentitySettings"/>.</summary>
internal sealed class ConfigureOpenIddictServer(OidcServerKeyStore keys, IIdentitySettings settings) : IConfigureOptions<OpenIddictServerOptions>
{
    public void Configure(OpenIddictServerOptions options)
    {
        options.SigningCredentials.Add(new Microsoft.IdentityModel.Tokens.SigningCredentials(keys.SigningKey, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256));
        options.EncryptionCredentials.Add(new Microsoft.IdentityModel.Tokens.EncryptingCredentials(
            keys.EncryptionKey, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaOAEP, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.Aes256CbcHmacSha512));

        var s = settings.Current;
        // Fixed issuer (decision of the user, 2026-11-30): the canonical public URL. Tokens are valid through any configured
        // public URL and the Host header influences neither the metadata nor the validation.
        options.Issuer = new Uri(s.CanonicalPublicUrl, UriKind.Absolute);
        options.AccessTokenLifetime = s.AccessTokenLifetime;
        options.RefreshTokenLifetime = s.PwaRefreshLifetime;
        // OpenIddict's own check gets the larger grace; RefreshTokenReuseDetection applies the one of each kind first (Q33).
        options.RefreshTokenReuseLeeway = s.DeviceRefreshReuseLeeway > s.RefreshReuseLeeway ? s.DeviceRefreshReuseLeeway : s.RefreshReuseLeeway;
    }
}
