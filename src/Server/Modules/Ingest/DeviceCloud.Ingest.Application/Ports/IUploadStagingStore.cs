namespace DeviceCloud.Ingest.Application.Ports;

/// <summary>An entry of the staging area: its key, bytes written and the last write time (ingest.md 3.1).</summary>
public sealed record StagingEntryInfo(string Key, long Length, DateTimeOffset LastWriteAt);

/// <summary>Size and free space of the volume that holds the staging area (ingest.md 12.11).</summary>
public sealed record StagingCapacity(long TotalBytes, long FreeBytes);

/// <summary>The staging file does not exist.</summary>
public sealed class StagingNotFoundException(string key) : Exception($"Staging entry '{key}' does not exist.")
{
    public string Key { get; } = key;
}

/// <summary>The write offset is not the current length of the staging file.</summary>
public sealed class StagingOffsetMismatchException(string key, long expectedOffset, long actualLength)
    : Exception($"Staging entry '{key}' has {actualLength} bytes but the write starts at {expectedOffset}.")
{
    public string Key { get; } = key;
    public long ExpectedOffset { get; } = expectedOffset;
    public long ActualLength { get; } = actualLength;
}

/// <summary>Local area where the bytes of an upload wait until they are verified (ingest.md 3.1).</summary>
public interface IUploadStagingStore
{
    /// <summary>Creates an empty entry. Idempotent: if it exists, it is left as is.</summary>
    Task CreateAsync(string key, CancellationToken ct);

    /// <exception cref="StagingNotFoundException"/>
    Task<long> GetLengthAsync(string key, CancellationToken ct);

    /// <summary>
    /// Appends at <paramref name="expectedOffset"/>, which must equal the current length. Syncs to disk, keeps what was written
    /// if cancelled, writes at most <paramref name="maxBytes"/> and returns the new length.
    /// </summary>
    /// <exception cref="StagingNotFoundException"/>
    /// <exception cref="StagingOffsetMismatchException"/>
    Task<long> AppendAsync(string key, long expectedOffset, Stream data, long maxBytes, CancellationToken ct);

    /// <exception cref="StagingNotFoundException"/>
    Task<Stream> OpenReadAsync(string key, CancellationToken ct);

    /// <summary>Idempotent.</summary>
    Task DeleteAsync(string key, CancellationToken ct);

    Task<IReadOnlyList<StagingEntryInfo>> ListAsync(CancellationToken ct);

    Task<long> GetAvailableBytesAsync(CancellationToken ct);

    Task<StagingCapacity> GetCapacityAsync(CancellationToken ct);
}
