namespace DeviceCloud.Agent.Pc.Core.Platform;

public interface ICredentialStore
{
    /// <summary>Null if there is no credential. InvalidDataException if the stored one cannot be decoded.</summary>
    Task<StoredCredential?> LoadAsync(CancellationToken ct);

    /// <summary>Atomic and durable.</summary>
    Task SaveAsync(StoredCredential credential, CancellationToken ct);

    Task DeleteAsync(CancellationToken ct);

    /// <summary>Permissions of the file and of its folder.</summary>
    Task<CredentialStoreHealth> CheckAsync(CancellationToken ct);
}

/// <summary>agente-pc.md 7.4. The refresh token never reaches logs: <see cref="ToString"/> omits it.</summary>
public sealed record StoredCredential(
    string RefreshToken,
    Guid DeviceId,
    IReadOnlyList<string> ServerUrls,
    string? CaCertificateSha256,
    string MachineId,
    DateTimeOffset IssuedAt,
    int FormatVersion = StoredCredential.CurrentFormatVersion)
{
    public const int CurrentFormatVersion = 1;

    public override string ToString() => $"StoredCredential {{ DeviceId = {DeviceId}, RefreshToken = *** }}";
}

public enum CredentialStoreStatus
{
    Secure,
    Insecure,
}

public enum CredentialStoreIssue
{
    ReadableByOthers,
    WritableByOthers,
    NotOwnedByUser,
}

/// <summary><paramref name="Issue"/> and <paramref name="Path"/> are set only when insecure.</summary>
public sealed record CredentialStoreHealth(CredentialStoreStatus Status, CredentialStoreIssue? Issue = null, LocalPath? Path = null);
