using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Storage.Contracts;

/// <summary>Outcome of <see cref="IStorageIngestion.EnsureFolderPathAsync"/> (storage.md 3.3). Busy: the retries of the unit of work ran out; try later.</summary>
public abstract record FolderResult
{
    /// <summary>Every folder of the path exists; <see cref="FolderNodeId"/> is the last one.</summary>
    public sealed record Ok(Guid FolderNodeId) : FolderResult;

    /// <summary>A segment of the path is a <c>File</c>.</summary>
    public sealed record NameConflict : FolderResult;

    public sealed record NodeInTrash : FolderResult;
    public sealed record Denied : FolderResult;
    public sealed record Busy : FolderResult;

    /// <summary>The base Node does not exist or is not a folder, or the path is not valid (forbidden characters, too deep; empty segments are ignored, they are not <c>Invalid</c>). <see cref="Code"/> is the stable error code.</summary>
    public sealed record Invalid(string Code) : FolderResult;
}

/// <summary>Facade of Storage for Ingest and Backup (storage.md 3.3). Each issue adds its members; this one brings the folder path.</summary>
public interface IStorageIngestion
{
    /// <summary>
    /// Creates the missing folders of a relative path (<c>DCIM/Camera/2026</c>, separator <c>/</c>) under <paramref name="baseNodeId"/>. Idempotent.
    /// Each segment is its own short transaction (storage.md 6.14, N2), so folders already created stay if a later segment fails.
    /// </summary>
    Task<FolderResult> EnsureFolderPathAsync(CurrentPrincipal principal, Guid baseNodeId, string relativePath, CancellationToken ct);
}
