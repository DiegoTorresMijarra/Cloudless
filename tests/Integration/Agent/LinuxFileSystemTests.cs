using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Platform.Linux;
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
        var fileSystem = FileSystem();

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
