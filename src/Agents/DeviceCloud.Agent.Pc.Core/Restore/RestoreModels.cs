using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Core.Restore;

/// <summary>Where the restored items go (agente-pc.md 9).</summary>
public abstract record RestoreTarget
{
    private RestoreTarget()
    {
    }

    /// <summary>A folder of the device, usually a new one; the listed Node is its root.</summary>
    public sealed record Folder(LocalPath Path) : RestoreTarget;

    /// <summary>The sources of the Jobs of the DeviceRoot.</summary>
    public sealed record InPlace : RestoreTarget;
}

/// <summary>One restore. The plan is stored under <see cref="CommandId"/>, so running it again resumes it.</summary>
/// <param name="CommandId">The <c>LocalCommand</c> of the restore, already stored.</param>
/// <param name="Path">Relative to the DeviceRoot, with <c>/</c>; empty for the whole DeviceRoot.</param>
public sealed record RestoreRequest(Guid CommandId, Guid RootNodeId, string Path, RestoreTarget Target)
{
    /// <summary>A past Version of the File at <see cref="Path"/>.</summary>
    public Guid? VersionId { get; init; }

    /// <summary>RFC 3339 instant: what there was then.</summary>
    public string? At { get; init; }

    public bool IncludeTrash { get; init; }

    public bool Overwrite { get; init; }

    public bool DryRun { get; init; }

    /// <summary>The limit the server publishes; never more than 4 are used.</summary>
    public int MaxConcurrentDownloads { get; init; } = 4;
}

/// <summary>Why an item was not restored, or why the restore did not start.</summary>
public static class RestoreReasons
{
    public const string Exists = "exists";
    public const string ReparsePointInPath = "reparse_point_in_path";
    public const string PathOutsideDestination = "path_outside_destination";
    public const string HashMismatch = "hash_mismatch";
    public const string VersionNotFound = "version_not_found";
    public const string NotAFile = "not_a_file";
    public const string DestinationWritableByOthers = "destination_writable_by_others";
    public const string NotADirectory = "not_a_directory";
    public const string AccessDenied = "access_denied";
    public const string DiskFull = "disk_full";
    public const string WriteFailed = "write_failed";
    public const string SourceNotConfigured = "source_not_configured";
}

public enum ReplacedFileLocation
{
    /// <summary>In the trash of the system.</summary>
    Trash,

    /// <summary>Next to the restored file, as <c>.dc-replaced-&lt;date&gt;</c>.</summary>
    Renamed,
}

/// <summary>Where the file that was in the way is now.</summary>
/// <param name="Path">The new name for <see cref="ReplacedFileLocation.Renamed"/>; null for the trash.</param>
public sealed record ReplacedFile(ReplacedFileLocation Location, LocalPath? Path);

/// <param name="LocalPath">Null when the device has no place for it (<see cref="RestoreReasons.SourceNotConfigured"/>).</param>
/// <param name="State">In a dry run, <see cref="RestoreItemState.Pending"/> means that it would be restored.</param>
public sealed record RestoreOutcome(
    string ServerPath,
    LocalPath? LocalPath,
    bool IsFolder,
    RestoreItemState State,
    string? Reason,
    ReplacedFile? Replaced,
    bool Unchanged = false);

/// <summary>The restore did not start.</summary>
public sealed record RestoreRejection(string Reason, LocalPath? Path);

public sealed record RestoreReport(RestoreRejection? Rejection, IReadOnlyList<RestoreOutcome> Items);
