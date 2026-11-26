using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Storage.Application;

namespace DeviceCloud.Contract.Tests;

/// <summary>Scenario "the contract suite passes with the reference adapter": FileSystem against <see cref="IBlobStoreContractTests"/>.</summary>
public sealed class FileSystemBlobStoreContractTests : IBlobStoreContractTests, IDisposable
{
    private readonly List<string> _roots = [];

    protected override Task<IBlobStore> CreateStoreAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "devicecloud-contract", Guid.NewGuid().ToString("N"));
        _roots.Add(root);
        return Task.FromResult<IBlobStore>(new FileSystemBlobStore(root));
    }

    public void Dispose()
    {
        foreach (var root in _roots.Where(Directory.Exists))
            Directory.Delete(root, recursive: true);
    }
}
