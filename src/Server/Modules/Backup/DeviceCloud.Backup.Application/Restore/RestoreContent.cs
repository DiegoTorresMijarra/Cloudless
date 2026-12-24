namespace DeviceCloud.Backup.Application.Restore;

/// <summary>Codes of the content of a restore (protocolo-backup.md 8.3 and 8.7).</summary>
public static class RestoreErrorCodes
{
    public const string VersionNotFound = "version_not_found";
    public const string RangeNotSatisfiable = "range_not_satisfiable";
    public const string TooManyDownloads = "too_many_downloads";
    public const string BlobMissing = "blob_missing";
}

/// <summary>One range as the header asks for it: <c>First-Last</c>, <c>First-</c> or <c>-Suffix</c>.</summary>
public readonly record struct RestoreByteRange(long? First, long? Last, long? Suffix);

/// <summary>An opened content. It holds one of the simultaneous downloads of the Device until it is disposed.</summary>
public sealed class RestoreContent(Stream content, long offset, long length, long totalSize, bool partial, string sha256, string fileName,
    IDisposable slot) : IAsyncDisposable
{
    public Stream Content => content;
    public long Offset => offset;
    public long Length => length;
    public long TotalSize => totalSize;
    public bool Partial => partial;
    public string Sha256 => sha256;
    public string FileName => fileName;

    public async ValueTask DisposeAsync()
    {
        try { await content.DisposeAsync(); }
        finally { slot.Dispose(); }
    }
}

/// <summary><see cref="TotalSize"/> is set with <c>range_not_satisfiable</c>, for <c>Content-Range: bytes */size</c>.</summary>
public sealed record RestoreContentOutcome(RestoreContent? Value, string? Code, long TotalSize = 0)
{
    public bool IsOk => Code is null;
}
