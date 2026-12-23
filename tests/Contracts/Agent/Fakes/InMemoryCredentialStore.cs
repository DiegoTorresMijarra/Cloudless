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

    public Task<StoredCredential?> LoadAsync(CancellationToken ct) => Task.FromResult<StoredCredential?>(null);

    public Task SaveAsync(StoredCredential credential, CancellationToken ct) => Task.CompletedTask;

    public Task DeleteAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<CredentialStoreHealth> CheckAsync(CancellationToken ct) =>
        Task.FromResult(new CredentialStoreHealth(CredentialStoreStatus.Insecure));
}
