using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Contract.Tests;

/// <summary>Issue 0046: behaviour that is specific to the FileSystem adapter (startup cleanup, root path checks, layout).</summary>
public sealed class FileSystemBlobStoreHardeningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "devicecloud-contract", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
        else if (File.Exists(_root))
            File.Delete(_root);
    }

    private static BlobHash HashOf(byte[] content) => BlobHash.FromBytes(System.Security.Cryptography.SHA256.HashData(content));

    private string BlobDirectory(BlobHash hash)
    {
        var value = hash.ToString();
        var dir = Path.Combine(_root, "blobs", value[..2], value[2..4]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    // Escenario: temporales huérfanos al arrancar
    [Fact]
    public async Task Orphan_temporary_files_are_removed_at_startup_and_never_listed()
    {
        var content = new byte[] { 1, 2, 3 };
        var hash = HashOf(content);
        var orphan = Path.Combine(BlobDirectory(hash), $"{hash}.{Guid.NewGuid():N}.tmp");
        await File.WriteAllBytesAsync(orphan, content);

        var store = new FileSystemBlobStore(_root);

        Assert.False(File.Exists(orphan));
        Assert.False(await store.ExistsAsync(hash, CancellationToken.None));
        await foreach (var _ in store.ListAsync(CancellationToken.None))
            Assert.Fail("Nothing should be listed.");
    }

    [Fact]
    public async Task A_temporary_file_that_appears_while_running_is_not_listed_nor_visible()
    {
        var store = new FileSystemBlobStore(_root);
        var content = new byte[] { 9, 9, 9 };
        var hash = HashOf(content);
        await File.WriteAllBytesAsync(Path.Combine(BlobDirectory(hash), $"{hash}.{Guid.NewGuid():N}.tmp"), content);

        Assert.False(await store.ExistsAsync(hash, CancellationToken.None));
        await foreach (var _ in store.ListAsync(CancellationToken.None))
            Assert.Fail("Nothing should be listed.");
    }

    [Fact]
    public async Task Blobs_are_laid_out_as_blobs_hh_hh_hash_under_the_root()
    {
        var store = new FileSystemBlobStore(_root);
        var content = new byte[] { 5, 6, 7 };
        var hash = HashOf(content);

        await store.PutAsync(hash, new MemoryStream(content), content.Length, CancellationToken.None);

        var value = hash.ToString();
        Assert.True(File.Exists(Path.Combine(_root, "blobs", value[..2], value[2..4], value)));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.tmp", SearchOption.AllDirectories));
    }

    // Escenario: ruta raíz no escribible
    [Fact]
    public void A_root_that_cannot_be_used_fails_with_a_message_that_names_the_path()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_root)!);
        File.WriteAllText(_root, "not a directory"); // a file where the directory should be: unusable even for root

        var error = Assert.Throws<BlobStoreRootException>(() => new FileSystemBlobStore(_root));

        Assert.Contains(_root, error.Message);
    }
}
