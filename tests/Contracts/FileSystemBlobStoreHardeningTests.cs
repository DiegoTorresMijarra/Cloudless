using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Contract.Tests.Support;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Contract.Tests;

/// <summary>Issue 0046: behaviour that is specific to the FileSystem adapter (startup cleanup, root path checks, layout).</summary>
public sealed class FileSystemBlobStoreHardeningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "devicecloud-contract", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(_root, recursive: true);
        }
        else if (File.Exists(_root))
        {
            File.Delete(_root);
        }
    }

    private static BlobHash HashOf(byte[] content) => BlobHash.FromBytes(System.Security.Cryptography.SHA256.HashData(content));

    private string BlobDirectory(BlobHash hash)
    {
        var value = hash.ToString();
        var dir = Path.Combine(_root, "blobs", value[..2], value[2..4]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task AssertNothingListedAsync(FileSystemBlobStore store)
    {
        await foreach (var _ in store.ListAsync(CancellationToken.None))
            Assert.Fail("Nothing should be listed.");
    }

    // Escenario: temporales huérfanos al arrancar
    [Fact]
    public async Task Old_orphan_temporary_files_are_removed_at_startup_and_never_listed()
    {
        var content = new byte[] { 1, 2, 3 };
        var hash = HashOf(content);
        var orphan = Path.Combine(BlobDirectory(hash), $"{hash}.{Guid.NewGuid():N}.tmp");
        await File.WriteAllBytesAsync(orphan, content);
        File.SetLastWriteTimeUtc(orphan, DateTime.UtcNow.AddHours(-2));
        Directory.CreateDirectory(_root);
        var oldProbe = Path.Combine(_root, ".write-check-old.tmp");
        await File.WriteAllBytesAsync(oldProbe, content);
        File.SetLastWriteTimeUtc(oldProbe, DateTime.UtcNow.AddHours(-2));

        var store = new FileSystemBlobStore(_root);
        await store.StartupCleanup;

        Assert.False(File.Exists(orphan));
        Assert.False(File.Exists(oldProbe));
        Assert.False(await store.ExistsAsync(hash, CancellationToken.None));
        await AssertNothingListedAsync(store);
    }

    [Fact]
    public async Task Recent_temporary_files_are_kept_but_never_visible_nor_listed()
    {
        var content = new byte[] { 4, 4, 4 };
        var hash = HashOf(content);
        var recent = Path.Combine(BlobDirectory(hash), $"{hash}.{Guid.NewGuid():N}.tmp");
        await File.WriteAllBytesAsync(recent, content);

        var store = new FileSystemBlobStore(_root);
        await store.StartupCleanup;

        Assert.True(File.Exists(recent), "A temporary younger than one hour may belong to a write in progress.");
        Assert.False(await store.ExistsAsync(hash, CancellationToken.None));
        await AssertNothingListedAsync(store);
    }

    [Fact]
    public async Task A_clean_startup_cleanup_reports_no_errors()
    {
        var errors = new List<Exception>();
        var store = new FileSystemBlobStore(_root, errors.Add);
        await store.StartupCleanup;
        Assert.Empty(errors);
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

    [Fact]
    public async Task No_temporary_file_is_left_after_a_cancelled_put()
    {
        var store = new FileSystemBlobStore(_root);
        var content = new GeneratedContent(50L * 1024 * 1024, seed: 61);
        using var cts = new CancellationTokenSource();

        await using (var source = new IBlobStoreContractTests.CancelAfterStream(content.Open(), 25L * 1024 * 1024, cts))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.PutAsync(content.Hash, source, content.Size, cts.Token));

        Assert.Empty(Directory.EnumerateFiles(_root, "*.tmp", SearchOption.AllDirectories));
        Assert.False(await store.ExistsAsync(content.Hash, CancellationToken.None));
    }

    [Fact]
    public async Task On_Linux_a_read_in_progress_completes_intact_after_the_blob_is_deleted()
    {
        if (!OperatingSystem.IsLinux())
            return; // Windows semantics differ; the contract suite accepts a clean failure there.

        var store = new FileSystemBlobStore(_root);
        var content = new GeneratedContent(4L * 1024 * 1024, seed: 62);
        await using (var source = content.Open())
            await store.PutAsync(content.Hash, source, content.Size, CancellationToken.None);

        await using var reader = await store.OpenReadAsync(content.Hash, null, CancellationToken.None);
        var head = new byte[1024 * 1024];
        await reader.ReadExactlyAsync(head);
        await store.DeleteAsync(content.Hash, CancellationToken.None);
        var rest = new MemoryStream();
        await reader.CopyToAsync(rest);

        var all = head.Concat(rest.ToArray()).ToArray();
        Assert.Equal(content.Size, all.Length);
        Assert.Equal(content.Hash, BlobHash.FromBytes(System.Security.Cryptography.SHA256.HashData(all)));
        Assert.False(await store.ExistsAsync(content.Hash, CancellationToken.None));
    }

    // Escenario: ruta raíz no escribible
    [Fact]
    public void A_root_that_is_a_file_fails_with_a_message_that_names_the_path()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_root)!);
        File.WriteAllText(_root, "not a directory");

        var error = Assert.Throws<BlobStoreRootException>(() => new FileSystemBlobStore(_root));

        Assert.Contains(_root, error.Message);
    }

    [FactIfNotRoot]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void An_existing_directory_without_write_permission_fails_with_a_message_that_names_the_path()
    {
        Directory.CreateDirectory(_root);
        File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        var error = Assert.Throws<BlobStoreRootException>(() => new FileSystemBlobStore(_root));

        Assert.Contains(_root, error.Message);
    }

    [Fact]
    public void A_path_with_an_invalid_character_fails_with_BlobStoreRootException_and_names_the_path()
    {
        var path = "/tmp/bad\0path";

        var error = Assert.Throws<BlobStoreRootException>(() => new FileSystemBlobStore(path));

        Assert.Contains("bad", error.Message);
    }

    [Fact]
    public async Task Put_syncs_the_directory_without_failing()
    {
        // The durable rename (fsync of the directory) is best effort and invisible; this checks that it does not break the write.
        var store = new FileSystemBlobStore(_root);
        var content = new byte[] { 8, 8 };

        await store.PutAsync(HashOf(content), new MemoryStream(content), content.Length, CancellationToken.None);

        Assert.True(await store.ExistsAsync(HashOf(content), CancellationToken.None));
    }

    /// <summary>Skipped (with a reason) when the user is root, because root ignores directory permissions; xunit 2 has no dynamic skip.</summary>
    private sealed class FactIfNotRootAttribute : FactAttribute
    {
        public FactIfNotRootAttribute()
        {
            if (OperatingSystem.IsWindows())
                Skip = "POSIX directory permissions do not apply on Windows.";
            else if (Environment.IsPrivilegedProcess)
                Skip = "Running as root (euid 0): root ignores directory permissions, so the case cannot be reproduced.";
        }
    }
}
