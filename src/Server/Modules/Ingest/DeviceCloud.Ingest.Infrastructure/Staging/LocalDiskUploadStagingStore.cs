using System.Text.RegularExpressions;
using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Ingest.Infrastructure.Staging;

/// <summary>Staging on the local disk: one file per key, named as the key (ingest.md 3.1).</summary>
public sealed partial class LocalDiskUploadStagingStore : IUploadStagingStore
{
    private const int BufferSize = 1024 * 1024;
    private readonly string _root;

    public LocalDiskUploadStagingStore(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _root = Path.GetFullPath(rootPath);
    }

    public Task CreateAsync(string key, CancellationToken ct)
    {
        var path = PathOf(key);
        Directory.CreateDirectory(_root);
        using var _ = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        return Task.CompletedTask;
    }

    public Task<long> GetLengthAsync(string key, CancellationToken ct)
    {
        var info = new FileInfo(PathOf(key));
        if (!info.Exists) throw new StagingNotFoundException(key);
        return Task.FromResult(info.Length);
    }

    public async Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct)
    {
        var path = PathOf(key);
        if (!File.Exists(path)) throw new StagingNotFoundException(key);
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read, BufferSize, FileOptions.WriteThrough | FileOptions.Asynchronous);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { throw new StagingNotFoundException(key); }
        await using (file)
        {
            if (file.Length != expectedOffset) throw new StagingOffsetMismatchException(key, expectedOffset, file.Length);
            file.Seek(0, SeekOrigin.End);
            var buffer = new byte[BufferSize];
            long written = 0;
            try
            {
                while (written < maxBytes)
                {
                    var want = (int)Math.Min(buffer.Length, maxBytes - written);
                    var read = await data.ReadAsync(buffer.AsMemory(0, want), ct);
                    if (read == 0) break;
                    // The bytes read are written even if the token fires now: what was received is kept.
                    await file.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None);
                    written += read;
                }
            }
            finally
            {
                await file.FlushAsync(CancellationToken.None);
                file.Flush(true);
            }
            return file.Length;
        }
    }

    public Task<Stream> OpenReadAsync(string key, CancellationToken ct)
    {
        try
        {
            return Task.FromResult<Stream>(new FileStream(PathOf(key), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { throw new StagingNotFoundException(key); }
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        var path = PathOf(key);
        try { File.Delete(path); } catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_root)) return Task.FromResult<IReadOnlyList<StagingEntryInfo>>([]);
        var list = new List<StagingEntryInfo>();
        foreach (var f in new DirectoryInfo(_root).EnumerateFiles())
            list.Add(new StagingEntryInfo(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero)));
        return Task.FromResult<IReadOnlyList<StagingEntryInfo>>(list);
    }

    public Task<long> GetAvailableBytesAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        return Task.FromResult(new DriveInfo(_root).AvailableFreeSpace);
    }

    public Task<StagingCapacity> GetCapacityAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_root);
        var drive = new DriveInfo(_root);
        return Task.FromResult(new StagingCapacity(drive.TotalSize, drive.AvailableFreeSpace));
    }

    private string PathOf(string key)
    {
        if (string.IsNullOrEmpty(key) || !KeyPattern().IsMatch(key)) throw new ArgumentException("Invalid staging key.", nameof(key));
        return Path.Combine(_root, key);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex KeyPattern();
}
