using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application;

/// <summary>Port over the physical Blob engine (ADR-0005). Adapters: S3 (SeaweedFS and RustFS profiles) and FileSystem.</summary>
public interface IBlobStore
{
    Task<bool> ExistsAsync(BlobHash hash, CancellationToken ct);

    /// <summary>Stores <paramref name="size"/> bytes of <paramref name="content"/> under <paramref name="hash"/>. Idempotent: if the Blob already exists nothing is written.</summary>
    Task PutAsync(BlobHash hash, Stream content, long size, CancellationToken ct);

    /// <summary>Opens the Blob (or the <paramref name="range"/> of it) for reading. Throws <see cref="BlobNotFoundException"/> if it does not exist.</summary>
    Task<Stream> OpenReadAsync(BlobHash hash, ByteRange? range, CancellationToken ct);

    /// <summary>Deletes the Blob. Idempotent: deleting a Blob that does not exist is not an error.</summary>
    Task DeleteAsync(BlobHash hash, CancellationToken ct);

    /// <summary>Every Blob exactly once, without pagination in the port (the adapter walks the engine's pages), for audit and GC.</summary>
    IAsyncEnumerable<BlobHash> ListAsync(CancellationToken ct);
}
