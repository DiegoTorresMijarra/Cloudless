namespace DeviceCloud.Approvals.Application.Ports;

/// <summary>What a confirmation token binds: never the parameters themselves, only their hash.</summary>
public sealed record ConfirmationPayload(Guid Jti, Guid CredentialId, string Tool, string ParamsHash, DateTimeOffset IssuedAt);

/// <summary>A token whose signature holds; whether it is still alive is for the use case to say.</summary>
public sealed record UnprotectedConfirmation(ConfirmationPayload Payload, DateTimeOffset ExpiresAt);

public interface IConfirmationProtector
{
    string Protect(ConfirmationPayload payload, TimeSpan lifetime);

    /// <summary>Null when the token is not one that <see cref="Protect"/> made.</summary>
    UnprotectedConfirmation? Unprotect(string token);
}
