using System.Runtime.CompilerServices;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Adapters.BlobStore.FileSystem;

/// <summary>Reference <see cref="IBlobStore"/> over a local directory, with the same physical key layout as the S3 adapter.</summary>
public sealed class FileSystemBlobStore : IBlobStore
{
    private const string TempExtension = ".tmp";
    private const string ProbePrefix = ".write-check-";

    /// <summary>Temporary files younger than this (before the start) are left alone: they may belong to a write that is still finishing.</summary>
    internal static readonly TimeSpan OrphanAge = TimeSpan.FromHours(1);

    private readonly string _root;

    /// <summary>
    /// Opens the store over <paramref name="rootPath"/>. The root belongs to a single process. The writability check is synchronous
    /// and throws <see cref="BlobStoreRootException"/> (it names the path); the removal of orphan temporary files runs in the
    /// background (<see cref="StartupCleanup"/>) because those files are never visible nor listed.
    /// </summary>
    /// <param name="onCleanupError">Receives the errors of the background cleanup (they never stop the Host).</param>
    public FileSystemBlobStore(string rootPath, Action<Exception>? onCleanupError = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        try
        {
            _root = Path.GetFullPath(rootPath);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new BlobStoreRootException($"The Blob directory '{rootPath}' (Storage:BlobStore:FileSystem:RootPath) is not a valid path: {e.Message}", e);
        }

        EnsureRootIsWritable();
        var threshold = DateTime.UtcNow - OrphanAge;
        StartupCleanup = Task.Run(() => RemoveOrphanTemporaryFiles(threshold, onCleanupError));
    }

    /// <summary>Completes when the background removal of orphan temporary files has finished (it never fails).</summary>
    public Task StartupCleanup { get; }

    private void EnsureRootIsWritable()
    {
        try
        {
            Directory.CreateDirectory(_root);
            var probe = Path.Combine(_root, $"{ProbePrefix}{Guid.NewGuid():N}{TempExtension}");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new BlobStoreRootException($"The Blob directory '{_root}' (Storage:BlobStore:FileSystem:RootPath) is not usable or not writable: {e.Message}", e);
        }
    }

    /// <summary>Removes the old temporary files of interrupted writes and of write checks (those older than <paramref name="threshold"/>).</summary>
    private void RemoveOrphanTemporaryFiles(DateTime threshold, Action<Exception>? onError)
    {
        try
        {
            var candidates = Directory.EnumerateFiles(_root, $"{ProbePrefix}*{TempExtension}", SearchOption.TopDirectoryOnly);
            var blobs = Path.Combine(_root, "blobs");
            if (Directory.Exists(blobs))
                candidates = candidates.Concat(Directory.EnumerateFiles(blobs, $"*{TempExtension}", SearchOption.AllDirectories));

            foreach (var file in candidates)
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < threshold)
                        File.Delete(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    onError?.Invoke(e); // A temporary that cannot be removed is still never listed nor visible.
                }
            }
        }
        catch (Exception e)
        {
            onError?.Invoke(e);
        }
    }

    public Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct) => Task.FromResult(File.Exists(PathOf(hash)));

    public async Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = PathOf(hash);
        if (File.Exists(path))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}{TempExtension}";
        try
        {
            await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await CopyExactlyAsync(content, target, size, ct);
                await target.FlushAsync(ct);
                target.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
            DirectorySync.TrySync(Path.GetDirectoryName(path)!); // makes the rename durable
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    public Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(PathOf(hash), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new BlobNotFoundException(hash);
        }

        if (range is not { } r)
            return Task.FromResult<Stream>(stream);

        return Task.FromResult<Stream>(new BoundedReadStream(stream, r.Offset, r.Length));
    }

    public Task DeleteAsync(BlobHash hash, CancellationToken ct)
    {
        try
        {
            File.Delete(PathOf(hash)); // Does not throw when the file is missing, but does when its directory is.
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing was ever stored under this prefix: idempotent.
        }

        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<BlobHash> ListAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var blobs = Path.Combine(_root, "blobs");
        if (!Directory.Exists(blobs))
            yield break;

        foreach (var file in Directory.EnumerateFiles(blobs, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (BlobHash.TryParse(Path.GetFileName(file), out var hash))
                yield return hash;
        }

        await Task.CompletedTask;
    }

    private string PathOf(BlobHash hash) => Path.Combine(_root, hash.ToObjectKey().Replace('/', Path.DirectorySeparatorChar));

    private static async Task CopyExactlyAsync(Stream source, Stream target, long size, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long remaining = size;
        while (remaining > 0)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct);
            if (read == 0)
                throw new InvalidDataException($"The content ended {remaining} bytes before the declared size of {size}.");
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            remaining -= read;
        }
    }
}
