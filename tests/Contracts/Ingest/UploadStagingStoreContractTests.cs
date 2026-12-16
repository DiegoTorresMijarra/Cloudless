using DeviceCloud.Contract.Tests.Support;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Infrastructure.Staging;

namespace DeviceCloud.Contract.Tests.Ingest;

public sealed class LocalDiskUploadStagingStoreContractTests : UploadStagingStoreContract, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "devicecloud-contract", Guid.NewGuid().ToString("N"));

    protected override IUploadStagingStore CreateStore() => new LocalDiskUploadStagingStore(_root);

    [Fact]
    public async Task File_name_is_the_key()
    {
        var store = CreateStore();
        await store.CreateAsync("abc_DEF-123", default);
        Assert.True(File.Exists(Path.Combine(_root, "abc_DEF-123")));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("")]
    [InlineData("..")]
    public async Task Keys_that_could_leave_the_root_are_rejected(string key)
    {
        var store = CreateStore();
        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateAsync(key, default));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { }
    }
}

public sealed class InMemoryUploadStagingStoreContractTests : UploadStagingStoreContract
{
    protected override IUploadStagingStore CreateStore() => new InMemoryUploadStagingStore();
}

public sealed class LowFreeSpaceStagingStoreTests
{
    [Fact]
    public async Task Reports_the_configured_free_space_and_delegates_the_rest()
    {
        var inner = new InMemoryUploadStagingStore();
        var store = new LowFreeSpaceStagingStore(inner, 1024);
        Assert.Equal(1024, await store.GetAvailableBytesAsync(default));
        await store.CreateAsync("k", default);
        await store.AppendAsync("k", 0, new MemoryStream(new byte[5]), long.MaxValue, default);
        Assert.Equal(5, await inner.GetLengthAsync("k", default));
    }
}
