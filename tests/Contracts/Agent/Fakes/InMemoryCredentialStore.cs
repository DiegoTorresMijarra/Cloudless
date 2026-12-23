using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Fakes;

/// <summary>What survives between store instances.</summary>
public sealed class InMemoryCredentialStorage
{
    public StoredCredential? Credential { get; set; }

    public bool ReadableByOthers { get; set; }
}

public sealed class InMemoryCredentialStore(InMemoryCredentialStorage? storage = null) : ICredentialStore
{
    public InMemoryCredentialStorage Storage { get; } = storage ?? new();

    public Task<StoredCredential?> LoadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Storage.Credential);
    }

    public Task SaveAsync(StoredCredential credential, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Storage.Credential = credential with { ServerUrls = [.. credential.ServerUrls] };
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Storage.Credential = null;
        return Task.CompletedTask;
    }

    public Task<CredentialStoreHealth> CheckAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Storage.ReadableByOthers
            ? new CredentialStoreHealth(
                CredentialStoreStatus.Insecure, CredentialStoreIssue.ReadableByOthers, new LocalPath("/config/credential"))
            : new CredentialStoreHealth(CredentialStoreStatus.Secure));
    }
}
