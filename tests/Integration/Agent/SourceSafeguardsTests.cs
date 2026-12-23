using System.Diagnostics;
using System.Runtime.CompilerServices;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Needs root and loop devices; skipped with the reason where the runner does not have them.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MountFactAttribute : FactAttribute
{
    private static readonly Lazy<string?> Unavailable = new(Probe);

    public MountFactAttribute() => Skip = Unavailable.Value;

    private static string? Probe()
    {
        if (!OperatingSystem.IsLinux())
            return "Linux only.";
        var work = Directory.CreateTempSubdirectory("dc-mountprobe-").FullName;
        try
        {
            var image = Path.Combine(work, "p.img");
            var mount = Directory.CreateDirectory(Path.Combine(work, "m")).FullName;
            using (var file = File.Create(image))
                file.SetLength(8 * 1024 * 1024);
            if (Shell.Run("mkfs.ext4", "-q", "-F", image).Code != 0 || Shell.Run("mount", "-o", "loop", image, mount).Code != 0)
                return "Mounting loop images is not allowed here (needs root and a free loop device).";
            Shell.Run("umount", mount);
            return null;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception)
        {
            return $"Mounting loop images is not available: {e.Message}";
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }
}

internal static class Shell
{
    public static (int Code, string Output) Run(string command, params string[] arguments)
    {
        var start = new ProcessStartInfo(command) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        _ = error.Result;
        return (process.ExitCode, output.Trim());
    }
}

/// <summary>The safeguards over a real Linux file system: real identities of volumes and folders.</summary>
public sealed class SourceSafeguardsTests : IDisposable
{
    private static readonly Guid Job = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly string _work = Directory.CreateTempSubdirectory("dc-safeguards-").FullName;
    private readonly List<string> _mounted = [];
    private readonly List<IndexEntry> _index = [];
    private SourceState? _state;

    public void Dispose()
    {
        foreach (var mount in Enumerable.Reverse(_mounted))
            Shell.Run("umount", mount);
        Directory.Delete(_work, recursive: true);
    }

    [Fact]
    public async Task A_root_folder_deleted_and_created_again_is_another_root()
    {
        var root = Folder("photos");
        Write(root, "a.txt", "b.txt");
        await RunAsync(root);

        // The new folder is created while the old one exists, so it cannot get its inode.
        var replacement = Folder("replacement");
        Write(replacement, "b.txt");
        Directory.Delete(root, recursive: true);
        Directory.Move(replacement, root);
        var result = await ScanAsync(root);

        Assert.Equal(SourceProbeState.Changed, result.State.LastProbe);
        Assert.Empty(result.DeletionCandidates);
    }

    [MountFact]
    public async Task An_unmounted_mount_point_reports_nothing_as_deleted()
    {
        var mount = Folder("usb");
        Mount("-t", "tmpfs", "tmpfs", mount);
        Write(mount, "a.txt", "b.txt");
        await RunAsync(mount);
        Unmount(mount);

        var result = await ScanAsync(mount);

        Assert.Equal(SourceProbeState.SuspiciousEmpty, result.State.LastProbe);
        Assert.Empty(result.DeletionCandidates);
        Assert.Empty(result.ForgottenPaths);
        Assert.Equal(BaselineState.Established, result.State.Baseline);
    }

    [MountFact]
    public async Task Another_disk_on_the_same_device_is_noticed_by_its_identity()
    {
        var mount = Folder("disk");
        var first = Image("a.img");
        var second = Image("b.img");
        var device = Attach(first);
        try
        {
            Mount(device, mount);
            Write(mount, "a.txt");
            await RunAsync(mount);
            Unmount(mount);
            Assert.Equal(0, Shell.Run("losetup", "-d", device).Code);
            Assert.Equal(0, Shell.Run("losetup", device, second).Code);
            Mount(device, mount);
            Write(mount, "other.txt");

            var result = await ScanAsync(mount);

            Assert.Equal(SourceProbeState.Changed, result.State.LastProbe);
            Assert.Empty(result.DeletionCandidates);
            Assert.Contains("other.txt", result.Candidates.Select(c => c.RelativePath));
        }
        finally
        {
            while (_mounted.Count > 0)
                Unmount(_mounted[^1]);
            Shell.Run("losetup", "-d", device);
        }
    }

    [MountFact]
    public async Task A_disk_removed_between_the_scan_and_the_batch_reports_no_deletion()
    {
        var mount = Folder("stick");
        Mount("-o", "loop", Image("stick.img"), mount);
        var root = Directory.CreateDirectory(Path.Combine(mount, "photos")).FullName;
        Write(root, "a.txt", "b.txt");
        await RunAsync(root);
        File.Delete(Path.Combine(root, "a.txt"));
        var result = await ScanAsync(root);
        var candidate = Assert.Single(result.DeletionCandidates);
        var verifier = new DeletionVerifier(new DiskFileSystem());
        Assert.Single(await verifier.VerifyAsync(new LocalPath(root), result.State, [candidate], CancellationToken.None));

        Unmount(mount);

        Assert.Empty(await verifier.VerifyAsync(new LocalPath(root), result.State, [candidate], CancellationToken.None));
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_work, name)).FullName;

    private static void Write(string folder, params string[] names)
    {
        foreach (var name in names)
            File.WriteAllText(Path.Combine(folder, name), name);
    }

    private string Image(string name)
    {
        var path = Path.Combine(_work, name);
        using (var file = File.Create(path))
            file.SetLength(8 * 1024 * 1024);
        Assert.Equal(0, Shell.Run("mkfs.ext4", "-q", "-F", "-E", "root_owner", path).Code);
        return path;
    }

    private static string Attach(string image)
    {
        var (code, device) = Shell.Run("losetup", "--find", "--show", image);
        Assert.Equal(0, code);
        return device;
    }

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

    private Task<SourceScanResult> ScanAsync(string root) =>
        new SafeSourceScanner(new DiskFileSystem(), new NoAgentFolders(_work), TimeProvider.System).ScanAsync(
            new SourceScanRequest(
                Job, 0, "Docs", root, Guid.Empty, DeleteMode.Propagate, new AgentFilters([], ["lost+found/"], null, false),
                new ScanLimits(1_000_000), 1, _state, _index),
            CancellationToken.None);

    /// <summary>A first run in which every candidate is uploaded and confirmed.</summary>
    private async Task RunAsync(string root)
    {
        var result = await ScanAsync(root);
        _state = result.State;
        Assert.Equal(BaselineState.Established, _state.Baseline);
        _index.AddRange(result.Candidates.Select(c => new IndexEntry(
            Job, "Docs", c.RelativePath, c.Size, c.MTimeUtc, c.Sha256, c.FileIdentity, IndexEntryState.Confirmed, null,
            Guid.Empty, DateTimeOffset.UtcNow)));
    }

    private sealed class NoAgentFolders(string work) : IProcessEnvironment
    {
        private readonly LocalPath _agent = new(Path.Combine(work, "agent"));

        public bool IsPrivilegedUser => false;

        public string MachineId => "machine";

        public AgentPaths Paths => new(_agent, _agent, _agent, _agent);

        public void EnterLowPriority()
        {
        }

        public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>Read-only reading of the disk with real identities, until the Linux adapter exists (0193).</summary>
    private sealed class DiskFileSystem : IFileSystem
    {
        public PathRules Rules => PathRules.Linux;

        public Task<SourceRootProbe> ProbeSourceRootAsync(LocalPath root, CancellationToken ct)
        {
            if (!Directory.Exists(root.Value))
                return Task.FromResult(new SourceRootProbe(false, null, null, null, false));
            var mount = Shell.Run("findmnt", "-n", "-o", "UUID,FSTYPE", "--target", root.Value).Output
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var isMountPoint = Shell.Run("findmnt", "-n", "--mountpoint", root.Value).Code == 0;
            var (volumeId, type) = mount.Length == 2 ? (mount[0], mount[1]) : ("no-uuid", mount[0]);
            var id = new FileId(Shell.Run("stat", "-c", "%i", root.Value).Output);

            return Task.FromResult(new SourceRootProbe(
                true, FsEntryType.Directory, new VolumeInfo(type, volumeId, false, true), new RootIdentity(volumeId, id),
                false));
        }

        public async IAsyncEnumerable<FsEntry> EnumerateAsync(LocalPath directory, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var info in new DirectoryInfo(directory.Value).EnumerateFileSystemInfos())
                yield return Entry(info);
        }

        public Task<FsEntry?> StatAsync(LocalPath path, CancellationToken ct)
        {
            FileSystemInfo info = Directory.Exists(path.Value) ? new DirectoryInfo(path.Value) : new FileInfo(path.Value);
            return Task.FromResult(info.Exists ? Entry(info) : null);
        }

        public Task<ReadHandle> OpenReadAsync(LocalPath path, CancellationToken ct) =>
            Task.FromResult(new ReadHandle(File.OpenRead(path.Value)));

        private static FsEntry Entry(FileSystemInfo info) => new(
            info.Name, new LocalPath(info.FullName),
            info is DirectoryInfo ? FsEntryType.Directory : FsEntryType.File,
            info is FileInfo file ? file.Length : 0,
            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), FsEntryAttributes.None, null);

        public Task<VolumeInfo> GetVolumeInfoAsync(LocalPath path, CancellationToken ct) => throw new NotSupportedException();

        public Task<DirectoryHandle> OpenDestinationRootAsync(LocalPath root, CancellationToken ct) => throw new NotSupportedException();

        public Task<DirectoryHandle> OpenOrCreateChildDirectoryAsync(DirectoryHandle parent, string name, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<WriteHandle> CreateTempAsync(DirectoryHandle dir, CancellationToken ct) => throw new NotSupportedException();

        public Task CommitTempAsync(
            WriteHandle temp, DirectoryHandle dir, string name, bool replace, DateTimeOffset mtime, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
