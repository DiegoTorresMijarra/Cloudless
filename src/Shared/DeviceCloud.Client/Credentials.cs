namespace DeviceCloud.Client;

/// <summary>What the client needs to keep being this Device. The implementer of <see cref="ICredentialSink"/> adds its own data.</summary>
public sealed record DeviceCredential(string RefreshToken, Guid DeviceId, DateTimeOffset IssuedAt)
{
    public override string ToString() => $"DeviceCredential {{ DeviceId = {DeviceId}, RefreshToken = *** }}";
}

public sealed record LinkResult(Guid DeviceId);

public enum DeviceSessionState { None, Active, RelinkRequired, ProtocolUnsupported, CredentialNotPersisted }

/// <summary>Implemented by whoever uses the client (cliente-dotnet.md 2).</summary>
public interface ICredentialSink
{
    Task<DeviceCredential?> LoadAsync(CancellationToken ct);

    /// <summary>Durable BEFORE the client uses the new token.</summary>
    Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct);

    Task ClearAsync(CancellationToken ct);
}

/// <summary>Credential and access token in memory (cliente-dotnet.md 4).</summary>
public interface IDeviceSession
{
    Task<LinkResult> LinkAsync(Uri server, string linkCode, string deviceName, string platform, CancellationToken ct);

    Task<string> GetAccessTokenAsync(CancellationToken ct);

    Task UnlinkAsync(bool revoke, CancellationToken ct);

    DeviceSessionState State { get; }
}

/// <summary>A session whose access token can be discarded after the server rejected it with 401.</summary>
internal interface IAccessTokenInvalidation
{
    /// <summary>Discards the access token only if it is still <paramref name="rejected"/>.</summary>
    void Invalidate(string rejected);
}
