namespace DeviceCloud.Identity.Contracts;

/// <summary>What an AI credential is: an opaque Token of kind <c>ai</c> or the grant of an OAuth client (identity.md 15.4).</summary>
public enum AiCredentialType { Token = 0, ClientGrant = 1 }

/// <summary>A reference to an AI credential that another module can keep and resolve later.</summary>
public sealed record AiCredentialRef(AiCredentialType Type, Guid Id)
{
    public static AiCredentialRef Token(Guid tokenId) => new(AiCredentialType.Token, tokenId);

    public static AiCredentialRef ClientGrant(Guid grantId) => new(AiCredentialType.ClientGrant, grantId);
}
