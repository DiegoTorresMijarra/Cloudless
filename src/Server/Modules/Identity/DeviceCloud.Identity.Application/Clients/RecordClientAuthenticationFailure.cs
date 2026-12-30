using System.Text.RegularExpressions;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Clients;

/// <summary>A client did not authenticate at the token or revocation endpoint (identity.md 15.9).</summary>
public sealed partial class RecordClientAuthenticationFailure(IIdentityProvider provider, IAuditLog audit, TimeProvider clock)
{
    private const int MaxClientIdLength = 64;

    // Nothing here is cancellable: the caller hanging up must not erase the trace of its attempt.
    public async Task ExecuteAsync(string? clientId, string? sourceAddress)
    {
        var known = (await provider.ListClientsAsync(CancellationToken.None))
            .FirstOrDefault(c => c.Kind == OAuthClientKind.ThirdParty && c.ClientId.Value == clientId);
        await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.Anonymous, IdentityAuditActions.OAuthClientAuthenticationFailed,
            AuditOutcome.Failed, null, Guid.TryParse(known?.ClientId.Value, out var id) ? id : null,
            new Dictionary<string, string> { ["clientId"] = Sanitize(clientId) }, sourceAddress), CancellationToken.None);
    }

    /// <summary>The id is text written by anyone: no secret material, no control characters, bounded.</summary>
    private static string Sanitize(string? clientId)
    {
        if (string.IsNullOrEmpty(clientId))
            return "(none)";
        var text = SecretMaterial().Replace(clientId, "[redacted]");
        text = Unexpected().Replace(text, "?");
        return text.Length <= MaxClientIdLength ? text : text[..MaxClientIdLength];
    }

    [GeneratedRegex("dc_(cs|ak|ai|rp)_[A-Za-z0-9_-]*", RegexOptions.IgnoreCase)]
    private static partial Regex SecretMaterial();

    [GeneratedRegex(@"[^A-Za-z0-9_.\-\[\]]")]
    private static partial Regex Unexpected();
}
