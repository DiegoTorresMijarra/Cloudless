namespace DeviceCloud.Agent.Pc.Core.Platform;

public interface IFileSystem
{
    /// <summary>Facts about a source root. Throws IOException or UnauthorizedAccessException if it cannot be inspected.</summary>
    Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct);

    /// <summary>Direct children, without following links. Throws if the folder itself is a link.</summary>
    IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, CancellationToken ct);

    /// <summary>lstat: null if nothing exists at the path.</summary>
    Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct);

    Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct);

    /// <summary>Shared read. <see cref="FileLockedException"/> if the system locks it; links are not followed.</summary>
    Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct);

    /// <summary><see cref="UnsafePathException"/> if it is a link or writable by other users.</summary>
    Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct);

    /// <summary>Opens the child without following links, creating it if missing.</summary>
    Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct);

    /// <summary>New exclusive temporary file <c>.dc-restore-&lt;random&gt;.tmp</c> inside the folder.</summary>
    Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct);

    /// <summary>Atomic move to <paramref name="name"/> with the given mtime. IOException if it exists and not <paramref name="replace"/>.</summary>
    Task CommitTempAsync(WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct);

    /// <summary>lstat of a child of an open folder: null if there is nothing with that name.</summary>
    Task<FsEntry?> StatAsync(DirectoryHandle dir, string name, CancellationToken ct);

    /// <summary>As <see cref="OpenReadAsync(LocalPath, CancellationToken)"/>, for a child of an open folder.</summary>
    Task<ReadHandle> OpenReadAsync(DirectoryHandle dir, string name, CancellationToken ct);

    /// <summary>Renames a child, never replacing: IOException if the new name is taken, FileNotFoundException if missing.</summary>
    Task RenameAsync(DirectoryHandle dir, string name, string newName, CancellationToken ct);

    /// <summary>Deletes a file (or a link itself) of an open folder; nothing happens if it is not there.</summary>
    Task DeleteFileAsync(DirectoryHandle dir, string name, CancellationToken ct);

    PathRules Rules { get; }
}

public enum FsEntryType
{
    File,
    Directory,

    /// <summary>Symbolic link, junction or a mount point inside a folder: never followed.</summary>
    Link,

    /// <summary>Device, socket, FIFO.</summary>
    Other,
}

[Flags]
public enum FsEntryAttributes
{
    None = 0,
    Hidden = 1,
    System = 2,

    /// <summary>Content lives in a cloud provider; reading it would download it.</summary>
    CloudPlaceholder = 4,

    /// <summary>The name on disk cannot be decoded (not UTF-8), so <see cref="FsEntry.Name"/> is only an approximation.</summary>
    UndecodableName = 8,
}

/// <summary>Opaque identity of a file inside its volume (inode, Windows file id).</summary>
public readonly record struct FileId(string Value);

public sealed record FsEntry(
    string Name,
    LocalPath Path,
    FsEntryType Type,
    long Size,
    DateTimeOffset LastWriteTimeUtc,
    FsEntryAttributes Attributes,
    FileId? FileId,
    string? Device = null);

/// <param name="VolumeId">UUID (Linux) or volume GUID and serial (Windows).</param>
/// <param name="FileIdentityStable">False where ids change between mounts (vfat, exFAT, FAT).</param>
public sealed record VolumeInfo(string FileSystemType, string VolumeId, bool IsNetwork, bool FileIdentityStable);

/// <summary>What identifies a source root when its baseline is established.</summary>
public sealed record RootIdentity(string VolumeId, FileId FileId);

/// <param name="IsEmptyMountPoint">The root is a mount point with nothing mounted on it and no content.</param>
/// <param name="Device">
/// The device the root is on where the platform has one (<c>st_dev</c>). Only good within one boot, so never stored.
/// </param>
public sealed record SourceRootProbe(
    bool Exists,
    FsEntryType? Type,
    VolumeInfo? Volume,
    RootIdentity? Identity,
    bool IsEmptyMountPoint,
    string? Device = null);

public class ReadHandle(Stream content) : IAsyncDisposable
{
    public Stream Content { get; } = content;

    public virtual async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}

/// <summary>An open folder of a restore destination. Only the file system that created it understands it.</summary>
public abstract class DirectoryHandle : IAsyncDisposable
{
    public abstract LocalPath Path { get; }

    public abstract ValueTask DisposeAsync();
}

/// <summary>A temporary file being written. Disposing it without committing deletes it.</summary>
public abstract class WriteHandle : IAsyncDisposable
{
    public abstract string TempName { get; }

    public abstract Stream Content { get; }

    public abstract ValueTask DisposeAsync();
}

public sealed class FileLockedException(LocalPath path, Exception? inner = null)
    : IOException($"The file is locked by another process: {path}", inner)
{
    public LocalPath Path { get; } = path;
}

public enum UnsafePathReason
{
    Link,
    NotADirectory,
    WritableByOthers,
}

/// <summary>A path that must not be used: using it could read or write somewhere else.</summary>
public sealed class UnsafePathException(LocalPath path, UnsafePathReason reason)
    : IOException($"Unsafe path ({reason}): {path}")
{
    public LocalPath Path { get; } = path;

    public UnsafePathReason Reason { get; } = reason;
}
