using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

public sealed class LinuxCredentialStore(LocalPath folder, Action<string>? note = null) : ICredentialStore
{
    internal Action<string>? TemporaryCreated { get; set; }

    public Task<StoredCredential?> LoadAsync(CancellationToken ct) => Task.FromResult<StoredCredential?>(null);

    public Task SaveAsync(StoredCredential credential, CancellationToken ct)
    {
        TemporaryCreated = null;
        note?.Invoke(folder.Value);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<CredentialStoreHealth> CheckAsync(CancellationToken ct) =>
        Task.FromResult(new CredentialStoreHealth(CredentialStoreStatus.Secure));
}
