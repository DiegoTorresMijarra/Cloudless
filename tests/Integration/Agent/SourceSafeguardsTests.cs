using System.Diagnostics;
using System.Runtime.Versioning;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.Platform.Linux;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>
/// Needs root and loop devices; skipped with the reason where the runner does not have them, unless <c>DC_REQUIRE_MOUNTS</c> is set: the CI
/// step that has them must fail rather than skip.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MountFactAttribute : FactAttribute
{
    private static readonly Lazy<string?> Unavailable = new(Probe);

    public MountFactAttribute() =>
        Skip = Environment.GetEnvironmentVariable("DC_REQUIRE_MOUNTS") == "1" ? null : Unavailable.Value;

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
            Shell.Unmount(mount);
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

    /// <summary>
    /// Between fork and exec, a process that another test starts holds a copy of every open file, also of those on this mount: umount says
    /// «busy» for an instant. A mount that stays busy is a file left open, and fails.
    /// </summary>
    public static void Unmount(string mount)
    {
        var waited = Stopwatch.StartNew();
        while (Run("umount", mount).Code != 0)
        {
            if (waited.Elapsed > TimeSpan.FromSeconds(5))
                throw new IOException($"{mount} is still busy: something keeps a file of it open.");
            Thread.Sleep(20);
        }
    }
}

/// <summary>The safeguards over a real Linux file system: real identities of volumes and folders.</summary>
[SupportedOSPlatform("linux")]
public sealed class SourceSafeguardsTests : IDisposable
{
    private static readonly Guid Job = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly string _work = Directory.CreateTempSubdirectory("dc-safeguards-").FullName;
    private readonly List<string> _mounted = [];
    private readonly List<IndexEntry> _index = [];
    private readonly Dictionary<string, string> _images = [];
    private SourceState? _state;

    public SourceSafeguardsTests()
    {
        // The disk that holds the plain folders: containers and CI runners have no udev links.
        if (OperatingSystem.IsLinux())
        {
            var source = Shell.Run("findmnt", "-n", "-o", "SOURCE", "-T", _work).Output;
            File.CreateSymbolicLink(Path.Combine(ByUuid, Guid.NewGuid().ToString()), source);
        }
    }

    public void Dispose()
    {
        foreach (var mount in Enumerable.Reverse(_mounted))
            Shell.Unmount(mount);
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
        var device = Attach(Image("usb.img"));
        try
        {
            Publish(device);
            Mount(device, mount);
            Write(mount, "a.txt", "b.txt");
            await RunAsync(mount);
            Unmount(mount);

            var result = await ScanAsync(mount);

            Assert.Equal(SourceProbeState.SuspiciousEmpty, result.State.LastProbe);
            Assert.Empty(result.DeletionCandidates);
            Assert.Empty(result.ForgottenPaths);
            Assert.Equal(BaselineState.Established, result.State.Baseline);
        }
        finally
        {
            Detach(device);
        }
    }

    [MountFact]
    public async Task A_volume_without_a_uuid_gets_no_baseline_and_reports_no_deletion()
    {
        var mount = Folder("ram");
        Mount("-t", "tmpfs", "tmpfs", mount);
        Write(mount, "a.txt", "b.txt");
        var first = await ScanAsync(mount);
        Unmount(mount);

        var second = await ScanAsync(mount);

        Assert.NotEqual(BaselineState.Established, first.State.Baseline);
        Assert.Equal(2, first.Candidates.Count);
        Assert.Empty(second.DeletionCandidates);
        Assert.Empty(second.ForgottenPaths);
    }

    /// <summary>Two tmpfs have no UUID and their roots have the same inode, as ZFS datasets do.</summary>
    [MountFact]
    public async Task A_source_with_the_inode_of_an_agent_folder_on_another_device_is_backed_up()
    {
        var agent = Folder("agent");
        Mount("-t", "tmpfs", "tmpfs", agent);
        var source = Folder("data");
        Mount("-t", "tmpfs", "tmpfs", source);
        Write(source, "a.txt");

        var result = await ScanAsync(source);

        Assert.Equal(["a.txt"], result.Candidates.Select(c => c.RelativePath));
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
            Publish(device);
            Mount(device, mount);
            Write(mount, "a.txt");
            await RunAsync(mount);
            Unmount(mount);
            Assert.Equal(0, Shell.Run("losetup", "-d", device).Code);
            // "losetup -d" returns before the kernel lets go of the device if udev is still reading it.
            var attached = Shell.Run("losetup", device, second);
            for (var tries = 0; attached.Code != 0 && tries < 50; tries++)
            {
                await Task.Delay(100);
                attached = Shell.Run("losetup", device, second);
            }

            Assert.True(attached.Code == 0, $"{attached}");
            Publish(device, second);
            Mount(device, mount);
            Write(mount, "other.txt");

            var result = await ScanAsync(mount);

            Assert.Equal(SourceProbeState.Changed, result.State.LastProbe);
            Assert.Empty(result.DeletionCandidates);
            Assert.Contains("other.txt", result.Candidates.Select(c => c.RelativePath));
        }
        finally
        {
            Detach(device);
        }
    }

    [MountFact]
    public async Task A_disk_removed_between_the_scan_and_the_batch_reports_no_deletion()
    {
        var mount = Folder("stick");
        var device = Attach(Image("stick.img"));
        try
        {
            Publish(device);
            Mount(device, mount);
            var root = Directory.CreateDirectory(Path.Combine(mount, "photos")).FullName;
            Write(root, "a.txt", "b.txt");
            await RunAsync(root);
            File.Delete(Path.Combine(root, "a.txt"));
            var result = await ScanAsync(root);
            var candidate = Assert.Single(result.DeletionCandidates);
            var verifier = new DeletionVerifier(FileSystem());
            Assert.Single(await verifier.VerifyAsync(new LocalPath(root), result.State, [candidate], CancellationToken.None));

            Unmount(mount);

            Assert.Empty(await verifier.VerifyAsync(new LocalPath(root), result.State, [candidate], CancellationToken.None));
        }
        finally
        {
            Detach(device);
        }
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_work, name)).FullName;

    private static void Write(string folder, params string[] names)
    {
        foreach (var name in names)
            File.WriteAllText(Path.Combine(folder, name), name);
    }

    private LinuxFileSystem FileSystem() => new(new LinuxFileSystemOptions { ByUuidPath = ByUuid });

    private string ByUuid => Folder("by-uuid");

    /// <summary>Links the UUID of the image attached to the device, as udev does.</summary>
    private void Publish(string device, string? image = null)
    {
        foreach (var old in new DirectoryInfo(ByUuid).GetFiles().Where(f => f.LinkTarget == device))
            old.Delete();
        File.CreateSymbolicLink(Path.Combine(ByUuid, _images[image ?? _attached[device]]), device);
    }

    private void Detach(string device)
    {
        while (_mounted.Count > 0)
            Unmount(_mounted[^1]);
        Shell.Run("losetup", "-d", device);
    }

    private string Image(string name)
    {
        var path = Path.Combine(_work, name);
        using (var file = File.Create(path))
            file.SetLength(8 * 1024 * 1024);
        _images[path] = Guid.NewGuid().ToString();
        Assert.Equal(0, Shell.Run("mkfs.ext4", "-q", "-F", "-E", "root_owner", "-U", _images[path], path).Code);
        return path;
    }

    private readonly Dictionary<string, string> _attached = [];

    private string Attach(string image)
    {
        var (code, device) = Shell.Run("losetup", "--find", "--show", image);
        Assert.Equal(0, code);
        _attached[device] = image;
        return device;
    }

    private void Mount(params string[] arguments)
    {
        Assert.Equal(0, Shell.Run("mount", arguments).Code);
        _mounted.Add(arguments[^1]);
    }

    private void Unmount(string mount)
    {
        Shell.Unmount(mount);
        _mounted.Remove(mount);
    }

    private Task<SourceScanResult> ScanAsync(string root) =>
        new SafeSourceScanner(FileSystem(), new NoAgentFolders(_work), TimeProvider.System).ScanAsync(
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

}
