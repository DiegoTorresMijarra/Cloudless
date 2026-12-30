using System.Text.Json;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace DeviceCloud.Adapters.Identity.OpenIddict;

/// <summary>How a manually registered client (identity.md 6.8) is stored in the OpenIddict application.</summary>
internal static class ThirdPartyClients
{
    public const string KindThirdParty = "third_party";
    public const string CreatedAtProperty = "dc_created_at";
    public const string SecretRotatedAtProperty = "dc_secret_rotated_at";
    public const string DisabledAtProperty = "dc_disabled_at";
    public const string DisableAuditedProperty = "dc_disable_audited";
    public const string CreatedByProperty = "dc_created_by";

    public static async Task<(bool ThirdParty, bool Disabled)> StateOfAsync(IOpenIddictApplicationManager applications, object application, CancellationToken ct)
    {
        var properties = await applications.GetPropertiesAsync(application, ct);
        return (properties.TryGetValue(FirstPartyClients.KindProperty, out var kind) && kind.GetString() == KindThirdParty,
            properties.ContainsKey(DisabledAtProperty));
    }

    public static async Task<bool> AllowsScopesAsync(IOpenIddictApplicationManager applications, object application,
        IEnumerable<string> scopes, CancellationToken ct)
    {
        // OpenIddict checks the scope permissions of a client except for openid and offline_access: the whole set is checked here.
        var permissions = await applications.GetPermissionsAsync(application, ct);
        return scopes.All(s => permissions.Contains(Permissions.Prefixes.Scope + s));
    }

    /// <summary>
    /// An https redirect_uri has to be, character by character, one of the registered ones. OpenIddict frees the port of any loopback
    /// URI of a native client (a client that also has an http loopback one), https included.
    /// </summary>
    public static async Task<bool> AllowsRedirectUriAsync(IOpenIddictApplicationManager applications, object application,
        string? redirectUri, CancellationToken ct) =>
        !IsHttps(redirectUri) || (await applications.GetRedirectUrisAsync(application, ct)).Contains(redirectUri!, StringComparer.Ordinal);

    public static bool IsHttps(string? redirectUri) =>
        Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>
    /// Writes redirect URIs and scopes. A loopback URI is stored without port and the client is native: that is what makes OpenIddict
    /// accept any port (RFC 8252 7.3). The port of an https URI, the host and the path always have to match exactly.
    /// </summary>
    public static void Apply(OpenIddictApplicationDescriptor descriptor, IReadOnlyList<string> redirectUris, IReadOnlyList<string> scopes)
    {
        descriptor.RedirectUris.Clear();
        var native = false;
        foreach (var value in redirectUris)
        {
            var uri = new Uri(value, UriKind.Absolute);
            if (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            {
                native = true;
                uri = new UriBuilder(uri) { Port = -1 }.Uri;
            }
            descriptor.RedirectUris.Add(uri);
        }
        descriptor.ApplicationType = native ? ApplicationTypes.Native : ApplicationTypes.Web;

        descriptor.Permissions.Clear();
        descriptor.Permissions.UnionWith([
            Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.Endpoints.Revocation,
            Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken, Permissions.ResponseTypes.Code,
        ]);
        descriptor.Permissions.UnionWith(scopes.Select(s => Permissions.Prefixes.Scope + s));
    }

    public static JsonElement Value(object value) => JsonSerializer.SerializeToElement(value);
}
