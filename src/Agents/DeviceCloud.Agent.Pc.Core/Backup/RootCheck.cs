using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>The one reading of a probe of a source root that scanning and deleting share (agente-pc.md 4.7).</summary>
internal static class RootCheck
{
    /// <summary>Returns null as the probe when it could not be done. An error is never an answer.</summary>
    public static async Task<SourceRootProbe?> TryProbeAsync(IFileSystem files, LocalPath root, CancellationToken ct)
    {
        try
        {
            return await files.ProbeSourceRootAsync(root, ct);
        }
        catch (Exception e) when (IsIoFailure(e, ct))
        {
            return null;
        }
    }

    /// <summary>A timeout of the file system itself is a failure; the cancellation of the caller is not.</summary>
    public static bool IsIoFailure(Exception e, CancellationToken ct) =>
        e is IOException or UnauthorizedAccessException
        || (e is OperationCanceledException && !ct.IsCancellationRequested);

    /// <summary>Why the root cannot be scanned, or <see cref="SourceProbeState.Ok"/> if it can.</summary>
    public static SourceProbeState Classify(SourceRootProbe? probe) => probe switch
    {
        null => SourceProbeState.Error,
        { Exists: false } => SourceProbeState.NotFound,
        { Volume.IsNetwork: true } => SourceProbeState.Unsupported,
        { Type: not (FsEntryType.File or FsEntryType.Directory) } => SourceProbeState.Error,
        { IsEmptyMountPoint: true } => SourceProbeState.SuspiciousEmpty,
        _ => SourceProbeState.Ok,
    };

    /// <summary>Whether the root is, for certain, the one that <paramref name="known"/> identifies.</summary>
    public static bool IsSameRoot(RootIdentity? known, SourceRootProbe probe) =>
        known is not null
        && probe.Identity is { } current
        && !string.IsNullOrEmpty(current.VolumeId)
        && string.Equals(current.VolumeId, known.VolumeId, StringComparison.Ordinal)
        && (probe.Volume?.FileIdentityStable != true || current.FileId == known.FileId);
}
