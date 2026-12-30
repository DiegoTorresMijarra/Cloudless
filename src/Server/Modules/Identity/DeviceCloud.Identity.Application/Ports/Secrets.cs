using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Identity.Application.Ports;

/// <summary>A freshly generated Token: the complete secret (shown once, never stored), its public prefix and the hash that is stored.</summary>
public sealed record GeneratedToken(TokenPrefix Prefix, string Secret, SecretHash Hash);

/// <summary>Port: random secrets and their hashes (identity.md 3.1). Only the Token part exists so far; Invitations use their own generator.</summary>
public interface ISecretGenerator
{
    /// <summary>A public prefix plus 256 bits of randomness in base64url, formatted as <see cref="TokenFormat"/>.</summary>
    GeneratedToken NewToken(TokenKind kind);

    /// <summary>SHA-256 of the complete token (the secrets are random with high entropy, not passwords).</summary>
    SecretHash HashToken(string token);

    /// <summary>A proof of reauthentication: <c>dc_rp_</c> plus 256 bits of randomness in base64url.</summary>
    string NewReauthenticationProof();

    /// <summary>The secret of a confidential OAuth client: <c>dc_cs_</c> plus 256 bits of randomness in base64url.</summary>
    string NewClientSecret();
}
