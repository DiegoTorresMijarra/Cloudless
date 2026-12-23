using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Contract.Tests.Agent.Platform;

public interface ICredentialStoreHarness : IAsyncDisposable
{
    /// <summary>A new store over the same storage, as a restarted process sees it.</summary>
    ICredentialStore OpenStore();

    /// <summary>Grants read access on the store's folder to other users.</summary>
    void MakeReadableByOthers();
}

public abstract class CredentialStoreContractTests : ContractSuite<ICredentialStoreHarness>
{
    private static StoredCredential Sample(string token = "rt-1") => new(
        token, Guid.Parse("0198a1b2-0000-7000-8000-000000000001"), ["https://nas.local", "https://backup.example"],
        "AB12", "machine-1", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

    private static void AssertSame(StoredCredential expected, StoredCredential? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.ServerUrls, actual.ServerUrls);
        Assert.Equal(expected, actual with { ServerUrls = expected.ServerUrls });
    }

    [Fact]
    public async Task Nothing_saved_loads_as_null() => Assert.Null(await Harness.OpenStore().LoadAsync(Ct));

    [Fact]
    public async Task A_saved_credential_is_recovered_after_reopening()
    {
        await Harness.OpenStore().SaveAsync(Sample(), Ct);

        AssertSame(Sample(), await Harness.OpenStore().LoadAsync(Ct));
    }

    [Fact]
    public async Task Saving_again_replaces_the_credential()
    {
        var store = Harness.OpenStore();
        await store.SaveAsync(Sample(), Ct);
        await store.SaveAsync(Sample("rt-2"), Ct);

        AssertSame(Sample("rt-2"), await Harness.OpenStore().LoadAsync(Ct));
    }

    [Fact]
    public async Task Delete_removes_it_and_is_idempotent()
    {
        var store = Harness.OpenStore();
        await store.SaveAsync(Sample(), Ct);
        await store.DeleteAsync(Ct);
        await store.DeleteAsync(Ct);

        Assert.Null(await Harness.OpenStore().LoadAsync(Ct));
    }

    [Fact]
    public async Task A_private_store_is_secure()
    {
        await Harness.OpenStore().SaveAsync(Sample(), Ct);

        var health = await Harness.OpenStore().CheckAsync(Ct);

        Assert.Equal(new CredentialStoreHealth(CredentialStoreStatus.Secure), health);
    }

    [Fact]
    public async Task A_store_readable_by_others_is_insecure_and_says_why()
    {
        var store = Harness.OpenStore();
        await store.SaveAsync(Sample(), Ct);
        Harness.MakeReadableByOthers();

        var health = await store.CheckAsync(Ct);

        Assert.Equal(CredentialStoreStatus.Insecure, health.Status);
        Assert.Equal(CredentialStoreIssue.ReadableByOthers, health.Issue);
        Assert.NotNull(health.Path);
    }
}
