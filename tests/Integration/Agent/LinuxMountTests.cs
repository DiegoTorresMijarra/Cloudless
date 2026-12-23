using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Real mounts inside a source or a destination: they are never followed.</summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxMountTests : IDisposable
{
    private readonly string _work = Directory.CreateTempSubdirectory("dc-mounts-").FullName;
    private readonly List<string> _mounted = [];

    public void Dispose()
    {
        foreach (var mount in Enumerable.Reverse(_mounted))
            Shell.Run("umount", mount);
        Directory.Delete(_work, recursive: true);
    }

    [MountFact]
    public async Task Another_file_system_inside_a_source_is_a_link()
    {
        var sub = Folder("root/other disk");
        Mount("-t", "tmpfs", "tmpfs", sub);

        await AssertLinkAsync(sub);
    }

    [MountFact]
    public async Task A_bind_mount_of_the_same_file_system_is_a_link()
    {
        var target = Folder("elsewhere");
        var sub = Folder("root/bound folder");
        Mount("--bind", target, sub);

        await AssertLinkAsync(sub);
    }

    [MountFact]
    public async Task A_bind_mounted_file_is_a_link()
    {
        var target = Path.Combine(_work, "target.txt");
        File.WriteAllText(target, "x");
        Folder("root");
        var file = Path.Combine(_work, "root", "file.txt");
        File.WriteAllText(file, "y");
        Mount("--bind", target, file);

        await AssertLinkAsync(file);
    }

    [MountFact]
    public async Task A_mount_point_inside_a_destination_is_not_entered()
    {
        var root = Folder("root");
        var sub = Folder("root/bound");
        Mount("--bind", Folder("elsewhere"), sub);
        var fileSystem = new LinuxFileSystem();
        await using var folder = await fileSystem.OpenDestinationRootAsync(new LocalPath(root), default);

        var error = await Assert.ThrowsAsync<UnsafePathException>(() =>
            fileSystem.OpenOrCreateChildDirectoryAsync(folder, "bound", default));

        Assert.Equal(UnsafePathReason.Link, error.Reason);
    }

    [MountFact]
    public async Task Mounting_over_an_indexed_folder_and_unmounting_it_reports_no_deletion()
    {
        var root = Folder("root");
        var sub = Folder("root/sub");
        File.WriteAllText(Path.Combine(root, "a.txt"), "a");
        File.WriteAllText(Path.Combine(sub, "b.txt"), "b");
        var byUuid = Folder("by-uuid");
        var source = Shell.Run("findmnt", "-n", "-o", "SOURCE", "-T", root).Output;
        File.CreateSymbolicLink(Path.Combine(byUuid, "0b8c1f2e-7d55-4a0e-9a53-000000000002"), source);
        var scanner = new SafeSourceScanner(
            new LinuxFileSystem(new LinuxFileSystemOptions { ByUuidPath = byUuid }),
            new LinuxProcessEnvironment(new LinuxEnvironmentOptions { Home = Folder("home"), Variable = _ => null }),
            TimeProvider.System);
        var index = new List<IndexEntry>();
        SourceState? state = null;

        async Task<SourceScanResult> ScanAsync() => await scanner.ScanAsync(
            new SourceScanRequest(
                Guid.Empty, 0, "Docs", root, Guid.Empty, DeleteMode.Propagate, new AgentFilters([], [], null, false),
                new ScanLimits(1_000_000), 1, state, index),
            CancellationToken.None);

        var first = await ScanAsync();
        state = first.State;
        Assert.Equal(BaselineState.Established, state.Baseline);
        index.AddRange(first.Candidates.Select(c => new IndexEntry(
            Guid.Empty, "Docs", c.RelativePath, c.Size, c.MTimeUtc, c.Sha256, c.FileIdentity, IndexEntryState.Confirmed, null,
            Guid.Empty, DateTimeOffset.UtcNow)));

        Mount("-t", "tmpfs", "tmpfs", sub);
        var mounted = await ScanAsync();
        state = mounted.State;
        index.RemoveAll(e => mounted.ForgottenPaths.Contains(e.RelativePath));
        Unmount(sub);
        var unmounted = await ScanAsync();

        Assert.Empty(mounted.DeletionCandidates);
        Assert.Empty(unmounted.DeletionCandidates);
    }

    private async Task AssertLinkAsync(string path)
    {
        var fileSystem = new LinuxFileSystem();

        var entries = await fileSystem.EnumerateAsync(new LocalPath(Path.Combine(_work, "root")), default).ToListAsync();

        Assert.Equal(FsEntryType.Link, Assert.Single(entries).Type);
        Assert.Equal(FsEntryType.Link, (await fileSystem.StatAsync(new LocalPath(path), default))?.Type);
    }

    private string Folder(string relative) => Directory.CreateDirectory(Path.Combine(_work, relative)).FullName;

    private void Mount(params string[] arguments)
    {
        Assert.Equal(0, Shell.Run("mount", arguments).Code);
        _mounted.Add(arguments[^1]);
    }

    private void Unmount(string mount)
    {
        Assert.Equal(0, Shell.Run("umount", mount).Code);
        _mounted.Remove(mount);
    }
}
