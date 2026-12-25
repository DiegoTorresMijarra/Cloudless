using System.Text.Json;
using DeviceCloud.Identity.Application.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenIddict.Abstractions;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>The first-party clients seeded at startup; the API never edits them (identity.md 6.8).</summary>
internal static class FirstPartyClients
{
    public const string Pwa = "devicecloud-pwa";
    public const string Android = "devicecloud-android";

    /// <summary>Exact redirect_uri of the Android app (ADR-0034): a reserved domain that never resolves; the app's WebView captures it.</summary>
    public const string AndroidRedirectUri = "https://app.devicecloud.invalid/oauth/callback";

    public const string Agent = "devicecloud-agent";
    public const string ApiScope = "dc.api";

    /// <summary>Name of the grant of the Device link code (identity.md 6.5, issue 0028).</summary>
    public const string DeviceLinkGrantType = DeviceCloud.Identity.Contracts.IdentityAuthentication.DeviceLinkCodeGrantType;

    public const string KindProperty = "dc_client_kind";
    public const string KindFirstParty = "first_party";

    public static OpenIddictApplicationDescriptor PwaDescriptor(IReadOnlyList<string> publicUrls) =>
        Interactive(Pwa, "Device Cloud (PWA)", publicUrls.Select(u => u.TrimEnd('/') + "/auth/callback"));

    /// <summary>The Android app (ADR-0034): the same flow as the PWA with its own, fixed redirect_uri.</summary>
    public static OpenIddictApplicationDescriptor AndroidDescriptor() => Interactive(Android, "App Android", [AndroidRedirectUri]);

    /// <summary>A public client of a person: authorization code with PKCE and refresh.</summary>
    private static OpenIddictApplicationDescriptor Interactive(string clientId, string displayName, IEnumerable<string> redirectUris)
    {
        var d = Base(clientId, displayName);
        d.Permissions.UnionWith([
            Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.Endpoints.Revocation,
            Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken, Permissions.ResponseTypes.Code,
            Permissions.Prefixes.Scope + Scopes.OpenId, Permissions.Prefixes.Scope + Scopes.Profile,
            Permissions.Prefixes.Scope + Scopes.OfflineAccess, Permissions.Prefixes.Scope + ApiScope,
        ]);
        d.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        foreach (var uri in redirectUris)
            d.RedirectUris.Add(new Uri(uri, UriKind.Absolute));
        return d;
    }

    public static OpenIddictApplicationDescriptor AgentDescriptor()
    {
        var d = Base(Agent, "Device Cloud (agent)");
        d.Permissions.UnionWith([
            Permissions.Endpoints.Token, Permissions.Endpoints.Revocation,
            Permissions.GrantTypes.RefreshToken, Permissions.Prefixes.GrantType + DeviceLinkGrantType,
            Permissions.Prefixes.Scope + Scopes.OfflineAccess, Permissions.Prefixes.Scope + ApiScope,
        ]);
        return d;
    }

    private static OpenIddictApplicationDescriptor Base(string clientId, string displayName)
    {
        var d = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            DisplayName = displayName,
            ClientType = ClientTypes.Public,
            ConsentType = ConsentTypes.Implicit,
        };
        d.Properties[KindProperty] = JsonSerializer.SerializeToElement(KindFirstParty);
        return d;
    }
}

/// <summary>
/// Applies the <c>oidc_*</c> migrations, creates the server keys and seeds the first-party clients, in that order, after the
/// Identity migrations (hosted services start in registration order). Only registered when migrations run at startup.
/// </summary>
internal sealed class OidcStartupHostedService(IServiceScopeFactory scopes, OidcServerKeyStore keys, IIdentitySettings settings) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OidcDbContext>().Database.MigrateAsync(cancellationToken);
        keys.EnsureLoaded();

        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        await Upsert(manager, FirstPartyClients.PwaDescriptor(settings.Current.PublicUrls), cancellationToken);
        await Upsert(manager, FirstPartyClients.AgentDescriptor(), cancellationToken);
        await Upsert(manager, FirstPartyClients.AndroidDescriptor(), cancellationToken);
    }

    private static async Task Upsert(IOpenIddictApplicationManager manager, OpenIddictApplicationDescriptor descriptor, CancellationToken ct)
    {
        var existing = await manager.FindByClientIdAsync(descriptor.ClientId!, ct);
        if (existing is null)
            await manager.CreateAsync(descriptor, ct);
        else
            await manager.UpdateAsync(existing, descriptor, ct); // keeps one row and refreshes redirect_uri from PublicUrls
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
