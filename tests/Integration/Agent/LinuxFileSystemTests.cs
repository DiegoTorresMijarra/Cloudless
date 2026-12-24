using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

[AttributeUsage(AttributeTargets.Method)]
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute() => Skip = OperatingSystem.IsLinux() ? null : "Linux only.";
}

/// <summary>Volumes and mounts as the adapter reads them, with injected <c>mountinfo</c>, <c>by-uuid</c> and <c>fstab</c>.</summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxFileSystemTests : IDisposable
{
    private const string Uuid = "7f3c1a90-1111-4222-8333-944444444444";
    private readonly string _work = Directory.CreateTempSubdirectory("dc-linuxfs-").FullName;

    public void Dispose() => Directory.Delete(_work, recursive: true);

    [LinuxFact]
    public async Task The_volume_is_identified_by_the_uuid_of_its_device()
    {
        var root = Folder("photos");
        var fileSystem = FileSystem(Mount("/", "ext4", Device()));

        var probe = await fileSystem.ProbeSourceRootAsync(new LocalPath(root), default);

        Assert.True(probe.Exists);
        Assert.Equal(Uuid, probe.Volume?.VolumeId);
        Assert.Equal(Uuid, probe.Identity?.VolumeId);
        Assert.False(string.IsNullOrEmpty(probe.Identity?.FileId.Value));
        Assert.True(probe.Volume?.FileIdentityStable);
        Assert.False(probe.Volume?.IsNetwork);
    }

    [LinuxFact]
    public async Task A_volume_without_a_uuid_has_an_empty_volume_id_and_keeps_its_file_identity()
    {
        var root = Folder("photos");
        var fileSystem = FileSystem(Mount("/", "overlay", "overlay"));

        var probe = await fileSystem.ProbeSourceRootAsync(new LocalPath(root), default);

        Assert.Equal("", probe.Volume?.VolumeId);
        Assert.False(string.IsNullOrEmpty(probe.Identity?.FileId.Value));
    }

    [LinuxTheory]
    [InlineData("vfat")]
    [InlineData("exfat")]
    [InlineData("msdos")]
    [InlineData("ntfs3")]
    [InlineData("fuseblk")]
    public async Task File_identity_is_not_stable_on_these_file_systems(string type)
    {
        var fileSystem = FileSystem(Mount("/", type, Device()));

        var volume = await fileSystem.GetVolumeInfoAsync(new LocalPath(_work), default);

        Assert.Equal(type, volume.FileSystemType);
        Assert.False(volume.FileIdentityStable);
        Assert.Equal(Uuid, volume.VolumeId);
    }

    [LinuxTheory]
    [InlineData("cifs")]
    [InlineData("nfs4")]
    [InlineData("fuse.sshfs")]
    public async Task A_source_under_a_network_mount_is_reported_as_network(string type)
    {
        var share = Folder("my share");
        var root = Folder("my share/photos");
        var fileSystem = FileSystem(Mount("/", "ext4", Device()), Mount(share, type, "//nas/share"));

        var probe = await fileSystem.ProbeSourceRootAsync(new LocalPath(root), default);

        Assert.True(probe.Volume?.IsNetwork);
        Assert.Equal("", probe.Volume?.VolumeId);
    }

    [LinuxFact]
    public async Task A_mount_point_listed_with_escapes_is_a_link_inside_its_folder_and_a_folder_as_root()
    {
        var mounted = Folder("root/my disk");
        var fileSystem = FileSystem(Mount("/", "ext4", Device()), Mount(mounted, "ext4", "/dev/other"));
        var root = new LocalPath(Path.Combine(_work, "root"));

        var entries = await fileSystem.EnumerateAsync(root, default).ToListAsync();

        Assert.Equal(FsEntryType.Link, Assert.Single(entries).Type);
        Assert.Equal(FsEntryType.Link, (await fileSystem.StatAsync(new LocalPath(mounted), default))?.Type);
        Assert.Equal(FsEntryType.Directory, (await fileSystem.ProbeSourceRootAsync(new LocalPath(mounted), default)).Type);
    }

    [LinuxFact]
    public async Task A_mount_folder_of_fstab_with_nothing_mounted_is_an_empty_mount_point()
    {
        var mount = Folder("usb disk");
        var plain = Folder("empty");
        var fstab = Path.Combine(_work, "fstab");
        File.WriteAllText(fstab, $"# disks\nUUID={Uuid} {Escape(mount)} ext4 noauto 0 2\n");
        var fileSystem = FileSystemWithFstab(fstab, Mount("/", "ext4", Device()));

        Assert.True((await fileSystem.ProbeSourceRootAsync(new LocalPath(mount), default)).IsEmptyMountPoint);
        Assert.False((await fileSystem.ProbeSourceRootAsync(new LocalPath(plain), default)).IsEmptyMountPoint);
    }

    [LinuxFact]
    public async Task A_missing_root_does_not_exist()
    {
        var probe = await FileSystem().ProbeSourceRootAsync(new LocalPath(Path.Combine(_work, "no", "such")), default);

        Assert.False(probe.Exists);
        Assert.Null(probe.Identity);
    }

    [LinuxFact]
    public async Task A_legitimate_replacement_character_in_a_name_is_not_undecodable()
    {
        var folder = Folder("names");
        File.WriteAllText(Path.Combine(folder, "a\uFFFD.txt"), "x");

        var entry = Assert.Single(await FileSystem().EnumerateAsync(new LocalPath(folder), default).ToListAsync());

        Assert.Equal("a\uFFFD.txt", entry.Name);
        Assert.Equal(FsEntryAttributes.None, entry.Attributes);
    }

    [LinuxFact]
    public async Task A_named_pipe_is_neither_a_file_nor_opened()
    {
        var pipe = Path.Combine(_work, "pipe");
        Assert.Equal(0, Shell.Run("mkfifo", pipe).Code);
        var fileSystem = FileSystem();

        Assert.Equal(FsEntryType.Other, (await fileSystem.StatAsync(new LocalPath(pipe), default))?.Type);
        await Assert.ThrowsAsync<IOException>(() =>
            fileSystem.OpenReadAsync(new LocalPath(pipe), default).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [LinuxFact]
    public async Task Reading_a_file_does_not_keep_its_owner_from_locking_it()
    {
        var file = Path.Combine(_work, "data.db");
        File.WriteAllText(file, "x");

        await using var handle = await FileSystem().OpenReadAsync(new LocalPath(file), default);

        // flock(1) takes the exclusive lock from another descriptor, as the application would.
        Assert.Equal(0, Shell.Run("flock", "--nonblock", "--exclusive", file, "true").Code);
    }

    [LinuxTheory]
    [InlineData("770", false)]
    [InlineData("702", false)]
    [InlineData("1777", true)]
    [InlineData("755", true)]
    public async Task A_destination_writable_by_others_is_rejected_unless_it_is_sticky_and_own(string mode, bool accepted)
    {
        var destination = Folder("destination");
        Assert.Equal(0, Shell.Run("chmod", mode, destination).Code);
        var fileSystem = Accounts(destination, otherPrimaryUser: true);

        var error = await Record.ExceptionAsync(async () =>
        {
            await using var handle = await fileSystem.OpenDestinationRootAsync(new LocalPath(destination), default);
        });

        Assert.Equal(accepted ? null : UnsafePathReason.WritableByOthers, (error as UnsafePathException)?.Reason);
        if (accepted)
            Assert.Null(error);
    }

    [LinuxTheory]
    [InlineData("")]
    [InlineData("me")]
    public async Task A_destination_writable_by_the_private_group_of_the_user_is_accepted(string members)
    {
        var destination = Folder("destination");
        Assert.Equal(0, Shell.Run("chmod", "770", destination).Code);
        var fileSystem = Accounts(destination, members: members);

        await using var root = await fileSystem.OpenDestinationRootAsync(new LocalPath(destination), default);
        await using var child = await fileSystem.OpenOrCreateChildDirectoryAsync(root, "photos", default);
        Assert.Equal(0, Shell.Run("chmod", "775", child.Path.Value).Code);
        await using var existing = await fileSystem.OpenOrCreateChildDirectoryAsync(root, "photos", default);
    }

    [LinuxTheory]
    [InlineData("primary group of another user")]
    [InlineData("another member of the group")]
    [InlineData("another member in a second entry of the gid")]
    [InlineData("not the primary group of the user")]
    [InlineData("user not in passwd")]
    [InlineData("group not in group")]
    [InlineData("no account files")]
    [InlineData("writable by others too")]
    public async Task A_group_writable_destination_is_rejected_unless_the_group_is_provably_private(string shape)
    {
        var destination = Folder("destination");
        Assert.Equal(0, Shell.Run("chmod", shape == "writable by others too" ? "772" : "770", destination).Code);
        var fileSystem = shape switch
        {
            "primary group of another user" => Accounts(destination, otherPrimaryUser: true),
            "another member of the group" => Accounts(destination, members: "me,guest"),
            "another member in a second entry of the gid" => Accounts(destination, secondEntryMembers: "guest"),
            "not the primary group of the user" => Accounts(destination, primaryGidOffset: 1),
            "user not in passwd" => Accounts(destination, listUser: false),
            "group not in group" => Accounts(destination, listGroup: false),
            "no account files" => new LinuxFileSystem(new LinuxFileSystemOptions
            {
                PasswdPath = Path.Combine(_work, "absent-passwd"),
                GroupPath = Path.Combine(_work, "absent-group"),
            }),
            _ => Accounts(destination),
        };

        var error = await Assert.ThrowsAsync<UnsafePathException>(async () =>
        {
            await using var handle = await fileSystem.OpenDestinationRootAsync(new LocalPath(destination), default);
        });

        Assert.Equal(UnsafePathReason.WritableByOthers, error.Reason);
    }

    /// <summary>With an extended ACL the group bits are its mask: someone outside the group may be the one who writes.</summary>
    [LinuxTheory]
    [InlineData(7, false)]
    [InlineData(5, true)]
    public async Task A_destination_with_an_extended_acl_is_accepted_only_if_the_acl_grants_no_write(int mask, bool accepted)
    {
        var destination = Folder("destination");
        SetAcl(destination, namedUser: 65534, mask);
        var fileSystem = Accounts(destination);

        var error = await Record.ExceptionAsync(async () =>
        {
            await using var handle = await fileSystem.OpenDestinationRootAsync(new LocalPath(destination), default);
        });

        Assert.Equal(accepted ? null : UnsafePathReason.WritableByOthers, (error as UnsafePathException)?.Reason);
        if (accepted)
            Assert.Null(error);
    }

    [LinuxTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Committing_never_replaces_unless_asked_also_without_renameat2(bool withoutRenameat2)
    {
        var destination = Folder("destination");
        File.WriteAllText(Path.Combine(destination, "taken.txt"), "old");
        var fileSystem = new LinuxFileSystem { UseRenameNoReplace = !withoutRenameat2 };
        await using var folder = await fileSystem.OpenDestinationRootAsync(new LocalPath(destination), default);

        await using (var temp = await fileSystem.CreateTempAsync(folder, default))
        {
            await temp.Content.WriteAsync("new"u8.ToArray());
            await Assert.ThrowsAsync<IOException>(() => fileSystem.CommitTempAsync(
                temp, folder, "taken.txt", replace: false, DateTimeOffset.UnixEpoch, default));
        }

        await using (var temp = await fileSystem.CreateTempAsync(folder, default))
        {
            await temp.Content.WriteAsync("new"u8.ToArray());
            await fileSystem.CommitTempAsync(temp, folder, "free.txt", replace: false, DateTimeOffset.UnixEpoch, default);
        }

        Assert.Equal("old", File.ReadAllText(Path.Combine(destination, "taken.txt")));
        Assert.Equal(
            ["free.txt", "taken.txt"],
            Directory.GetFileSystemEntries(destination).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("new", File.ReadAllText(Path.Combine(destination, "free.txt")));
    }

    [LinuxFact]
    public async Task The_identity_of_a_btrfs_root_names_its_subvolume()
    {
        var root = Folder("photos");

        var first = await FileSystem(Btrfs(_work, "rw,space_cache=v2,subvolid=256,subvol=/@home"))
            .ProbeSourceRootAsync(new LocalPath(root), default);
        var other = await FileSystem(Btrfs(_work, "rw,space_cache=v2,subvolid=257,subvol=/@home"))
            .ProbeSourceRootAsync(new LocalPath(root), default);

        Assert.Contains(Uuid, first.Identity?.VolumeId);
        Assert.NotEqual(first.Identity?.VolumeId, other.Identity?.VolumeId);
        Assert.Equal(first.Identity?.VolumeId, first.Volume?.VolumeId);
    }

    [LinuxFact]
    public async Task A_btrfs_mount_that_does_not_say_its_subvolume_gives_no_identity()
    {
        var root = Folder("photos");

        var probe = await FileSystem(Btrfs(_work, "rw")).ProbeSourceRootAsync(new LocalPath(root), default);

        Assert.Equal("", probe.Identity?.VolumeId);
    }

    /// <summary>
    /// A subvolume nested below the mount point has its own <c>st_dev</c> and no line of its own; any other real device
    /// (<c>/dev/shm</c>) stands for it.
    /// </summary>
    [LinuxFact]
    public async Task A_btrfs_root_in_a_subvolume_below_the_mount_point_gives_no_identity()
    {
        var nested = Directory.CreateDirectory($"/dev/shm/dc-subvolume-{Guid.NewGuid():N}").FullName;
        try
        {
            var fileSystem = FileSystem(Btrfs("/", "rw,subvolid=5,subvol=/"));

            var probe = await fileSystem.ProbeSourceRootAsync(new LocalPath(nested), default);
            var above = await fileSystem.ProbeSourceRootAsync(new LocalPath("/"), default);

            Assert.NotEqual(above.Device, probe.Device);
            Assert.NotEqual("", above.Identity?.VolumeId);
            Assert.Equal("", probe.Identity?.VolumeId);
            Assert.Equal("", probe.Volume?.VolumeId);
        }
        finally
        {
            Directory.Delete(nested);
        }
    }

    /// <summary>An index kept with the plain UUID, as before, must not turn into deletions.</summary>
    [LinuxFact]
    public async Task A_btrfs_baseline_of_the_old_format_deletes_nothing()
    {
        var root = Folder("photos");
        File.WriteAllText(Path.Combine(root, "kept.txt"), "k");
        var fileSystem = FileSystem(Btrfs(_work, "rw,subvolid=256,subvol=/@home"));
        var inode = (await fileSystem.ProbeSourceRootAsync(new LocalPath(root), default)).Identity!.FileId;
        var job = Guid.NewGuid();
        var previous = new SourceState(
            job, 0, "Docs", root, Guid.Empty, new RootIdentity(Uuid, inode), BaselineState.Established,
            DateTimeOffset.UtcNow, true, null, false, SourceProbeState.Ok, 1);
        var gone = new IndexEntry(
            job, "Docs", "gone.txt", 1, DateTimeOffset.UtcNow, new string('a', 64), null, IndexEntryState.Confirmed,
            null, Guid.Empty, DateTimeOffset.UtcNow);
        var agent = new LocalPath(Path.Combine(_work, "agent"));

        var result = await new SafeSourceScanner(fileSystem, new AgentAt(agent), TimeProvider.System).ScanAsync(
            new SourceScanRequest(
                job, 0, "Docs", root, Guid.Empty, DeleteMode.Propagate, new AgentFilters([], [], null, false),
                new ScanLimits(1_000_000), 1, previous, [gone]),
            default);

        Assert.Equal(SourceProbeState.Changed, result.State.LastProbe);
        Assert.Empty(result.DeletionCandidates);
        Assert.Equal(["gone.txt"], result.ForgottenPaths);
        Assert.NotEqual(Uuid, result.State.RootIdentity?.VolumeId);
    }

    private string Btrfs(string point, string options) =>
        $"/ {Escape(point)} rw,relatime shared:1 - btrfs {Escape(Device())} {options}";

    private sealed class AgentAt(LocalPath folder) : IProcessEnvironment
    {
        public bool IsPrivilegedUser => false;

        public string MachineId => "machine";

        public AgentPaths Paths => new(folder, folder, folder, folder);

        public void EnterLowPriority()
        {
        }

        public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private string Folder(string relative) => Directory.CreateDirectory(Path.Combine(_work, relative)).FullName;

    /// <summary>A device that the injected by-uuid folder names <see cref="Uuid"/>.</summary>
    private string Device()
    {
        var device = Path.Combine(_work, "device");
        var byUuid = Folder("by-uuid");
        if (!File.Exists(device))
        {
            File.WriteAllText(device, "");
            File.CreateSymbolicLink(Path.Combine(byUuid, Uuid), device);
        }

        return device;
    }

    /// <summary>
    /// Injected <c>passwd</c> and <c>group</c> where the user running the tests is "me" and, unless told otherwise, the
    /// group of the folder is private to it.
    /// </summary>
    private LinuxFileSystem Accounts(
        string folder,
        string members = "",
        string? secondEntryMembers = null,
        bool otherPrimaryUser = false,
        int primaryGidOffset = 0,
        bool listUser = true,
        bool listGroup = true)
    {
        // A folder the tests have just created belongs to the user running them.
        var owner = Shell.Run("stat", "--format=%u %g", folder).Output.Trim().Split(' ');
        var (uid, gid) = (long.Parse(owner[0], CultureInfo.InvariantCulture), long.Parse(owner[1], CultureInfo.InvariantCulture));
        var passwd = Path.Combine(_work, "passwd");
        var group = Path.Combine(_work, "group");
        File.WriteAllLines(passwd,
        [
            listUser ? $"me:x:{uid}:{gid + primaryGidOffset}::/home/me:/bin/sh" : "nobody:x:65534:65534::/:/bin/false",
            $"guest:x:{uid + 1000}:{(otherPrimaryUser ? gid : gid + 1000)}::/home/guest:/bin/sh",
        ]);
        List<string> groups = [listGroup ? $"me:x:{gid}:{members}" : $"other:x:{gid + 2000}:"];
        if (secondEntryMembers is not null)
            groups.Add($"alias:x:{gid}:{secondEntryMembers}");
        File.WriteAllLines(group, groups);
        return new LinuxFileSystem(new LinuxFileSystemOptions { PasswdPath = passwd, GroupPath = group });
    }

    /// <summary>Writes <c>system.posix_acl_access</c> as <c>setfacl -m u:ID:rwx</c> would, without needing the tool.</summary>
    private static void SetAcl(string folder, uint namedUser, int mask)
    {
        using var value = new MemoryStream();
        using var writer = new BinaryWriter(value);
        writer.Write(2u); // POSIX_ACL_XATTR_VERSION
        foreach (var (tag, permissions, id) in new (ushort, int, uint)[]
        {
            (0x01, 7, uint.MaxValue), (0x02, 7, namedUser), (0x04, 0, uint.MaxValue),
            (0x10, mask, uint.MaxValue), (0x20, 0, uint.MaxValue),
        })
        {
            writer.Write(tag);
            writer.Write((ushort)permissions);
            writer.Write(id);
        }

        var bytes = value.ToArray();
        var result = SetXattr(folder, "system.posix_acl_access", bytes, bytes.Length, 0);
        Assert.True(result == 0, $"setxattr failed with errno {Marshal.GetLastPInvokeError()}.");
    }

    [DllImport("libc", EntryPoint = "setxattr", SetLastError = true)]
    private static extern int SetXattr(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        byte[] value,
        nint size,
        int flags);

    private static string Escape(string path) => path.Replace("\\", "\\134").Replace(" ", "\\040");

    private static string Mount(string point, string type, string source) =>
        $"/ {Escape(point)} rw,relatime shared:1 - {type} {Escape(source)} rw";

    private LinuxFileSystem FileSystem(params string[] mounts) => FileSystemWithFstab(Path.Combine(_work, "no-fstab"), mounts);

    private LinuxFileSystem FileSystemWithFstab(string fstab, params string[] mounts)
    {
        var table = Path.Combine(_work, "mountinfo");
        File.WriteAllLines(table, mounts.Select((m, i) => $"{900000 + i} 1 250:{i} {m}"));
        return new LinuxFileSystem(new LinuxFileSystemOptions
        {
            MountInfoPath = mounts.Length == 0 ? "/proc/self/mountinfo" : table,
            ByUuidPath = Folder("by-uuid"),
            FstabPath = fstab,
        });
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class LinuxTheoryAttribute : TheoryAttribute
{
    public LinuxTheoryAttribute() => Skip = OperatingSystem.IsLinux() ? null : "Linux only.";
}
