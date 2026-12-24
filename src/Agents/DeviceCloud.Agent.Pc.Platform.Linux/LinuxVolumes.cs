using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>Volume facts of a mount. A volume id is only given when it is known for certain.</summary>
internal static class LinuxVolumes
{
    private static readonly HashSet<string> NetworkTypes = new(StringComparer.Ordinal)
    {
        "nfs", "nfs4", "cifs", "smb3", "smbfs", "sshfs", "fuse.sshfs", "ceph", "glusterfs", "fuse.glusterfs", "davfs",
        "fuse.davfs2", "fuse.rclone", "fuse.s3fs", "afs",
    };

    /// <summary>Their inode numbers are made up on each mount.</summary>
    private static readonly HashSet<string> UnstableIdentityTypes = new(StringComparer.Ordinal)
    {
        "vfat", "exfat", "msdos", "ntfs", "ntfs3", "fuseblk",
    };

    public static VolumeInfo Describe(Mount mount, string byUuidPath)
    {
        var network = NetworkTypes.Contains(mount.Type);
        var id = network ? "" : Uuid(mount, byUuidPath);
        if (id.Length > 0 && mount.Type == "btrfs")
            id = Subvolume(mount) is { } subvolume ? $"{id}/{subvolume}" : "";
        return new VolumeInfo(mount.Type, id, network, !UnstableIdentityTypes.Contains(mount.Type));
    }

    /// <summary>
    /// Every subvolume of a btrfs shares its UUID and numbers its files on its own. The id is never given to another
    /// subvolume of the file system, and renaming the subvolume keeps it.
    /// </summary>
    private static string? Subvolume(Mount mount) =>
        mount.Options.Split(',').FirstOrDefault(o => o.StartsWith("subvolid=", StringComparison.Ordinal));

    /// <summary>The by-uuid link of the device of the mount; empty for tmpfs, overlay and the like.</summary>
    private static string Uuid(Mount mount, string byUuidPath)
    {
        if (!Directory.Exists(byUuidPath))
            return "";

        var source = mount.Source.StartsWith('/') ? Resolve(mount.Source) : null;
        foreach (var link in Directory.EnumerateFileSystemEntries(byUuidPath).Order(StringComparer.Ordinal))
        {
            // By device number first: "/dev/root" and similar sources are not real paths.
            var device = Native.TryStat(null, Native.Text(link), out _, flags: 0);
            if (device is { IsBlockDevice: true } && device.Device == mount.Device)
                return Path.GetFileName(link);
            if (source is not null && Resolve(link) == source)
                return Path.GetFileName(link);
        }

        return "";
    }

    private static string? Resolve(string path)
    {
        using var handle = Native.TryOpen(null, Native.Text(path), Native.O_PATH, 0, out _);
        return handle is null ? null : Native.PathOf(handle);
    }
}
