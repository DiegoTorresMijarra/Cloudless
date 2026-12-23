using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Storage.Contracts;

/// <summary>Outcome of <see cref="IStorageRestoreReads.ResolvePathAsync"/>.</summary>
public abstract record RestoreResolveResult
{
    /// <summary><see cref="Path"/> goes from the base Node with <c>/</c>, with the stored names; empty for the base Node itself.</summary>
    public sealed record Found(Guid NodeId, StorageNodeKind Kind, string Path, bool Trashed) : RestoreResolveResult;

    public sealed record NotFound : RestoreResolveResult;
}

/// <summary>
/// One Node of a restore listing. <see cref="RelativePath"/> goes from the listed Node with <c>/</c>; empty for the listed Node itself. The
/// Version fields are those of the current Version of a <c>File</c> (or, with <c>at</c>, of the one that was current then) and are null otherwise.
/// </summary>
public sealed record RestoreEntry(
    Guid NodeId, string RelativePath, StorageNodeKind Kind, Guid? VersionId, long? Size, string? Sha256, DateTimeOffset? SourceMTime,
    int? VersionCount, bool Trashed, DateTimeOffset? TrashedAt);

/// <summary>Outcome of <see cref="IStorageRestoreReads.ListAsync"/>.</summary>
public abstract record RestoreListingPage
{
    /// <summary>A page can hold fewer items than asked, or none, and still have a cursor (storage.md 13.2).</summary>
    public sealed record Listed(IReadOnlyList<RestoreEntry> Items, string? NextCursor) : RestoreListingPage;

    public sealed record NotFound : RestoreListingPage;

    /// <summary>The cursor was tampered with, belongs to another user or query, or expired.</summary>
    public sealed record InvalidCursor : RestoreListingPage;
}

public sealed record RestoreVersion(
    Guid VersionId, long Size, string Sha256, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt, bool IsCurrent, Guid? DeviceId);

/// <summary>Outcome of <see cref="IStorageRestoreReads.ListVersionsAsync"/>.</summary>
public abstract record RestoreVersionsResult
{
    /// <summary>The Versions go newest first (order key of storage.md 2.4).</summary>
    public sealed record Found(Guid NodeId, bool Trashed, IReadOnlyList<RestoreVersion> Versions) : RestoreVersionsResult;

    public sealed record NotFound : RestoreVersionsResult;
}

/// <summary>Bytes <see cref="Offset"/> to <c>Offset + Length - 1</c> of a content.</summary>
public readonly record struct VersionRange(long Offset, long Length);

/// <summary>Outcome of <see cref="IStorageRestoreReads.OpenVersionAsync"/>.</summary>
public abstract record VersionReadResult
{
    /// <summary><see cref="OpenRead"/> opens the content, whole (null) or a range of it.</summary>
    public sealed record Found(
        Func<VersionRange?, CancellationToken, Task<Stream>> OpenRead, long Size, string ContentHash, Guid NodeId, bool Trashed) : VersionReadResult;

    public sealed record NotFound : VersionReadResult;

    /// <summary>The Version references a Blob that the engine does not have (storage.md 6.9).</summary>
    public sealed record BlobMissing : VersionReadResult;
}

/// <summary>
/// The reads of a restore (storage.md 13.2). Every call is authorized with the principal given, with the <c>404</c> rule of Q90: what the
/// principal cannot read is <c>NotFound</c>. It only reads: nothing ever leaves the trash.
/// </summary>
public interface IStorageRestoreReads
{
    /// <summary>Resolves a relative path, segment by segment, from <paramref name="baseNodeId"/>.</summary>
    Task<RestoreResolveResult> ResolvePathAsync(CurrentPrincipal principal, Guid baseNodeId, IReadOnlyList<string> segments, bool includeTrash,
        CancellationToken ct);

    /// <summary>
    /// The direct children of <paramref name="nodeId"/> or, with <paramref name="recursive"/>, the Node and its flattened subtree by levels.
    /// A File gives only itself.
    /// </summary>
    Task<RestoreListingPage> ListAsync(CurrentPrincipal principal, Guid nodeId, bool recursive, DateTimeOffset? at, bool includeTrash,
        string? cursor, int limit, CancellationToken ct);

    /// <summary>Every Version with <c>history</c>; only the current one with <c>read</c>.</summary>
    Task<RestoreVersionsResult> ListVersionsAsync(CurrentPrincipal principal, Guid fileNodeId, bool includeTrash, CancellationToken ct);

    /// <summary><c>read</c> for the current Version, <c>history</c> for the others; also of a File in the trash.</summary>
    Task<VersionReadResult> OpenVersionAsync(CurrentPrincipal principal, Guid versionId, CancellationToken ct);
}
