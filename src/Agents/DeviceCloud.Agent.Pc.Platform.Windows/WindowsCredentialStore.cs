using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary><c>credential.bin</c>, protected with DPAPI for the current user (agente-pc.md 7.4).</summary>
/// <param name="note">Receives what was repaired; never anything of the credential.</param>
public sealed class WindowsCredentialStore(LocalPath folder, Action<string>? note = null) : ICredentialStore
{
    /// <summary>The fixed entropy of the product: it keeps the blob apart from others of the same user.</summary>
    internal const string Entropy = "DeviceCloud.Agent.Credential.v1";

    public Task<StoredCredential?> LoadAsync(CancellationToken ct) => throw new NotImplementedException(folder.Value);

    public Task SaveAsync(StoredCredential credential, CancellationToken ct) => throw new NotImplementedException();

    public Task DeleteAsync(CancellationToken ct) => throw new NotImplementedException();

    public Task<CredentialStoreHealth> CheckAsync(CancellationToken ct) =>
        throw new NotImplementedException(note?.ToString());
}
