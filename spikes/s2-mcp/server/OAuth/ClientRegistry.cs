using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace S2.McpServer.OAuth;

public sealed record ClientRegistration(string Type, string Name, IReadOnlyList<string> RedirectUris);

public sealed record RegisteredClient(string ClientId, string? ClientSecret);

/// <summary>The three ways of getting a client into the store without Dynamic Client Registration.</summary>
public sealed class ClientRegistry(IOpenIddictApplicationManager applications, SpikeSettings settings)
{
    /// <summary>Manual registration, as the superadmin would do from the PWA (identity.md §6.8 and §15.9).</summary>
    public async Task<RegisteredClient?> RegisterAsync(ClientRegistration registration, CancellationToken cancellationToken)
    {
        Func<Uri, bool>? allowed = registration.Type switch
        {
            "public" or "confidential" => uri => uri.Scheme == Uri.UriSchemeHttps,
            "loopback" => IsLoopbackRedirect,
            _ => null,
        };
        if (allowed is null || Parse(registration.RedirectUris, allowed) is not { } redirectUris)
        {
            return null;
        }

        var confidential = registration.Type == "confidential";
        var descriptor = Describe(
            "s2_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)),
            registration.Name,
            redirectUris,
            native: registration.Type == "loopback");
        if (confidential)
        {
            descriptor.ClientType = ClientTypes.Confidential;
            descriptor.ClientSecret = "dc_cs_" + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        }

        await applications.CreateAsync(descriptor, cancellationToken);
        return new RegisteredClient(descriptor.ClientId!, descriptor.ClientSecret);
    }

    public async Task SaveMetadataClientAsync(
        string clientId, ClientMetadata document, CancellationToken cancellationToken)
    {
        if (document.ClientId != clientId)
        {
            throw new ClientMetadataRejectedException("client_id does not match the document URL");
        }

        var redirectUris = Parse(document.RedirectUris, uri => uri.Scheme == Uri.UriSchemeHttps || IsLoopbackRedirect(uri))
            ?? throw new ClientMetadataRejectedException("redirect_uris missing or not acceptable");
        var descriptor = Describe(
            clientId, document.ClientName ?? clientId, redirectUris, native: redirectUris.All(IsLoopbackRedirect));

        var existing = await applications.FindByClientIdAsync(clientId, cancellationToken);
        if (existing is null)
        {
            await applications.CreateAsync(descriptor, cancellationToken);
        }
        else
        {
            await applications.UpdateAsync(existing, descriptor, cancellationToken);
        }
    }

    private static bool IsLoopbackRedirect(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;

    private static List<Uri>? Parse(IReadOnlyList<string>? values, Func<Uri, bool> allowed)
    {
        var uris = new List<Uri>();
        foreach (var value in values ?? [])
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Fragment.Length > 0 || !allowed(uri))
            {
                return null;
            }

            uris.Add(uri);
        }

        return uris.Count > 0 ? uris : null;
    }

    private OpenIddictApplicationDescriptor Describe(
        string clientId, string name, IEnumerable<Uri> redirectUris, bool native)
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            DisplayName = name,
            ClientType = ClientTypes.Public,
            // Native is what makes OpenIddict ignore the port of a loopback redirect (RFC 8252 §7.3).
            ApplicationType = native ? ApplicationTypes.Native : ApplicationTypes.Web,
            ConsentType = ConsentTypes.Explicit,
        };
        descriptor.RedirectUris.UnionWith(redirectUris);
        descriptor.Permissions.UnionWith(
        [
            Permissions.Endpoints.Authorization,
            Permissions.Endpoints.Token,
            Permissions.GrantTypes.AuthorizationCode,
            Permissions.GrantTypes.RefreshToken,
            Permissions.ResponseTypes.Code,
            Permissions.Prefixes.Scope + SpikeSettings.McpScope,
            Permissions.Prefixes.Scope + SpikeSettings.OtherScope,
            Permissions.Prefixes.Scope + SpikeSettings.DeleteScope,
        ]);
        descriptor.Permissions.UnionWith(settings.Resources.Select(resource => Permissions.Prefixes.Resource + resource));
        descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        return descriptor;
    }
}
