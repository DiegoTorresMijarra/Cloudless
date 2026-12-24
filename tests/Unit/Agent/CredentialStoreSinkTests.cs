using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Client;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

/// <summary>Issue 0201: the sink only removes or replaces the credential it handed out or saved.</summary>
public sealed class CredentialStoreSinkTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static StoredCredential Credential(string token) =>
        new(token, Guid.NewGuid(), ["http://server"], null, "machine", DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task Clearing_leaves_a_credential_linked_meanwhile()
    {
        var store = new Memory { Stored = Credential("old") };
        var sink = new CredentialStoreSink(store, "machine");
        await sink.LoadAsync(Ct);
        store.Stored = Credential("new");

        await sink.ClearAsync(Ct);

        Assert.Equal("new", store.Stored?.RefreshToken);
    }

    [Fact]
    public async Task A_late_rotation_does_not_overwrite_a_credential_linked_meanwhile()
    {
        var store = new Memory { Stored = Credential("old") };
        var sink = new CredentialStoreSink(store, "machine");
        var handed = (await sink.LoadAsync(Ct))!;
        store.Stored = Credential("new");

        await sink.PersistRotatedAsync(handed with { RefreshToken = "rotated" }, Ct);

        Assert.Equal("new", store.Stored?.RefreshToken);
    }

    [Fact]
    public async Task Its_own_credential_is_rotated_and_cleared()
    {
        var store = new Memory { Stored = Credential("old") };
        var sink = new CredentialStoreSink(store, "machine");
        var handed = (await sink.LoadAsync(Ct))!;

        await sink.PersistRotatedAsync(handed with { RefreshToken = "rotated" }, Ct);
        Assert.Equal("rotated", store.Stored?.RefreshToken);
        await sink.ClearAsync(Ct);

        Assert.Null(store.Stored);
    }

    private sealed class Memory : ICredentialStore
    {
        public StoredCredential? Stored;

        public Task<StoredCredential?> LoadAsync(CancellationToken ct) => Task.FromResult(Stored);

        public Task SaveAsync(StoredCredential credential, CancellationToken ct)
        {
            Stored = credential;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CancellationToken ct)
        {
            Stored = null;
            return Task.CompletedTask;
        }

        public Task<CredentialStoreHealth> CheckAsync(CancellationToken ct) =>
            Task.FromResult(new CredentialStoreHealth(CredentialStoreStatus.Secure));
    }
}
