using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>
/// The state, configuration, log and binary folders of the agent, which are never backed up (agente-pc.md 4.2). They are
/// recognised by their path and by their file id, so another way in does not get there. A file id is only unique per
/// device (every btrfs subvolume and ZFS dataset numbers its own), so it says nothing without the device.
/// </summary>
internal sealed class AgentFolders
{
    private readonly string[] _paths;
    private readonly List<Folder> _identities;
    private readonly PathRules _rules;

    private AgentFolders(string[] paths, List<Folder> identities, PathRules rules)
    {
        _paths = paths;
        _identities = identities;
        _rules = rules;
    }

    public static async Task<AgentFolders> LocateAsync(IFileSystem files, AgentPaths paths, CancellationToken ct)
    {
        LocalPath[] folders = [paths.State, paths.Config, paths.Logs, paths.Binaries];
        var identities = new List<Folder>();
        foreach (var folder in folders)
        {
            if (await IdentityAsync(files, folder, ct) is { } identity)
                identities.Add(identity);
        }

        return new AgentFolders(folders.Select(f => f.Value).ToArray(), identities, files.Rules);
    }

    /// <summary>Whether the path is one of the folders or is inside one.</summary>
    public bool Contains(LocalPath path)
    {
        var comparison = _rules.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return _paths.Any(folder => path.Value.StartsWith(folder, comparison)
            && (path.Value.Length == folder.Length || path.Value[folder.Length] == _rules.Separator));
    }

    /// <summary>
    /// The device decides where both sides have one; it holds within one boot, which is all this needs. Elsewhere the
    /// volume id does, and an empty one is never the same as another.
    /// </summary>
    public bool Is(FileId id, string? device, string? volumeId) => _identities.Any(folder => folder.Id == id
        && (folder.Device is not null && device is not null
            ? string.Equals(folder.Device, device, StringComparison.Ordinal)
            : !string.IsNullOrEmpty(volumeId) && string.Equals(folder.VolumeId, volumeId, StringComparison.Ordinal)));

    /// <summary>Whether a source is one of the folders or is inside one, however it is reached.</summary>
    public async Task<bool> ContainsRootAsync(IFileSystem files, LocalPath root, CancellationToken ct)
    {
        for (LocalPath? folder = root; folder is not null; folder = folder.Parent)
        {
            if (Contains(folder)
                || (await IdentityAsync(files, folder, ct) is { } identity
                    && Is(identity.Id, identity.Device, identity.VolumeId)))
                return true;
        }

        return false;
    }

    private static async Task<Folder?> IdentityAsync(IFileSystem files, LocalPath folder, CancellationToken ct)
    {
        try
        {
            var probe = await files.ProbeSourceRootAsync(folder, ct);
            return probe is { Type: FsEntryType.Directory, Identity: { } identity }
                ? new Folder(identity.FileId, probe.Device, identity.VolumeId)
                : null;
        }
        catch (Exception e) when (RootCheck.IsIoFailure(e, ct))
        {
            // A folder that cannot be looked at cannot be walked into either.
            return null;
        }
    }

    private sealed record Folder(FileId Id, string? Device, string VolumeId);
}
