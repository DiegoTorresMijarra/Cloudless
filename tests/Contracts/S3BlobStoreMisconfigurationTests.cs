using DeviceCloud.Adapters.BlobStore.S3;
using DeviceCloud.Contract.Tests.Support;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Contract.Tests;

/// <summary>Adapter-specific behaviour (not part of the port contract): a missing S3 container is a configuration error, never a "Blob not found".</summary>
public abstract class S3BlobStoreMisconfigurationTests(S3EngineFixture fixture)
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private S3BlobStore StoreOverMissingContainer() =>
        new(fixture.Engine.Options($"missing-{Guid.NewGuid():N}"));

    private static BlobHash AnyHash() => GeneratedContent.HashOf("x"u8);

    [Fact]
    public async Task Exists_over_a_missing_container_throws_a_configuration_exception()
    {
        using var store = StoreOverMissingContainer();

        await Assert.ThrowsAsync<BlobStoreConfigurationException>(() => store.ExistsAsync(AnyHash(), Ct));
    }

    [Fact]
    public async Task Open_read_over_a_missing_container_is_not_a_blob_not_found()
    {
        using var store = StoreOverMissingContainer();

        await Assert.ThrowsAsync<BlobStoreConfigurationException>(() => store.OpenReadAsync(AnyHash(), null, Ct));
        await Assert.ThrowsAsync<BlobStoreConfigurationException>(() => store.OpenReadAsync(AnyHash(), new ByteRange(0, 10), Ct));
    }

    [Fact]
    public async Task Put_over_a_missing_container_throws_a_configuration_exception()
    {
        using var store = StoreOverMissingContainer();
        var content = "x"u8.ToArray();

        await Assert.ThrowsAsync<BlobStoreConfigurationException>(() => store.PutAsync(AnyHash(), new MemoryStream(content), content.Length, Ct));
    }

    [Fact]
    public async Task Ensure_bucket_tolerates_a_container_that_already_exists()
    {
        using var store = new S3BlobStore(fixture.Engine.Options($"twice-{Guid.NewGuid():N}"));

        await store.EnsureBucketAsync(Ct);
        await store.EnsureBucketAsync(Ct);
        Assert.False(await store.ExistsAsync(AnyHash(), Ct));
    }

    [Fact]
    public void Profile_is_required()
    {
        var options = fixture.Engine.Options("any");
        options.Profile = null;

        Assert.Throws<InvalidOperationException>(() => new S3BlobStore(options));
    }
}

[Trait("Engine", "seaweedfs")]
public sealed class SeaweedFsMisconfigurationTests(SeaweedFsFixture fixture) : S3BlobStoreMisconfigurationTests(fixture), IClassFixture<SeaweedFsFixture>;

[Trait("Engine", "rustfs")]
public sealed class RustFsMisconfigurationTests(RustFsFixture fixture) : S3BlobStoreMisconfigurationTests(fixture), IClassFixture<RustFsFixture>;
