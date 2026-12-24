using System.Globalization;
using System.Runtime.InteropServices;
using DeviceCloud.Agent.Pc.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>Where the adapter reads the process environment from; tests point these elsewhere.</summary>
public sealed class LinuxEnvironmentOptions
{
    public string Home { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    public string MachineIdPath { get; init; } = "/etc/machine-id";

    public string BaseDirectory { get; init; } = AppContext.BaseDirectory;
}

/// <summary>XDG folders, machine id, instance lock and low priority (agente-pc.md 3.1 and 8.2).</summary>
public sealed class LinuxProcessEnvironment(LinuxEnvironmentOptions? options = null) : IProcessEnvironment
{
    private const string Name = "devicecloud-agent";
    private const string SystemBinaries = "/opt/devicecloud-agent";

    private readonly LinuxEnvironmentOptions _options = options ?? new();

    public bool IsPrivilegedUser => Native.GetEuid() == 0;

    public string MachineId => File.ReadAllText(_options.MachineIdPath).Trim();

    public AgentPaths Paths
    {
        get
        {
            var state = Xdg("XDG_STATE_HOME", ".local/state");
            var system = _options.BaseDirectory.StartsWith(SystemBinaries + "/", StringComparison.Ordinal);
            return new AgentPaths(
                state,
                Xdg("XDG_CONFIG_HOME", ".config"),
                state.Append("logs"),
                system ? new LocalPath(SystemBinaries) : Xdg("XDG_DATA_HOME", ".local/share"));
        }
    }

    public void EnterLowPriority()
    {
        // Nice and I/O class belong to each thread; new threads inherit them from their creator.
        var setIoPriority = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => 251L,
            Architecture.Arm64 => 30L,
            _ => 0L,
        };
        foreach (var task in Directory.EnumerateDirectories("/proc/self/task"))
        {
            // A thread may end meanwhile: failures are not an error.
            var thread = int.Parse(Path.GetFileName(task), CultureInfo.InvariantCulture);
            _ = Native.SetPriority(0 /* PRIO_PROCESS */, thread, 19);
            if (setIoPriority != 0)
                _ = Native.Syscall(setIoPriority, 1 /* IOPRIO_WHO_PROCESS */, thread, 3 << 13 /* idle class */);
        }
    }

    public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Paths.Config;
        PrivateFiles.EnsureFolder(folder);

        // The folder is locked as well: deleting the file would otherwise let a second instance lock a new one.
        var directory = Native.Open(null, Native.Text(folder.Value), Native.O_RDONLY, 0, folder.Value);
        if (Native.FLock(directory, Native.LOCK_EX | Native.LOCK_NB) != 0)
        {
            var busy = Marshal.GetLastPInvokeError();
            directory.Dispose();
            return busy == Native.EWOULDBLOCK ? Task.FromResult<IAsyncDisposable?>(null) : throw Native.Error(busy, folder.Value);
        }

        var path = folder.Append("agent.lock").Value;
        var handle = Native.Open(
            null, Native.Text(path), Native.O_RDWR | Native.O_CREAT | Native.O_NOFOLLOW, PrivateFiles.FileMode, path);
        if (Native.FLock(handle, Native.LOCK_EX | Native.LOCK_NB) == 0)
            return Task.FromResult<IAsyncDisposable?>(new Held(directory, handle));

        var errno = Marshal.GetLastPInvokeError();
        handle.Dispose();
        directory.Dispose();
        return errno == Native.EWOULDBLOCK ? Task.FromResult<IAsyncDisposable?>(null) : throw Native.Error(errno, path);
    }

    // The XDG specification says relative values are ignored.
    private LocalPath Xdg(string variable, string fallback) =>
        new LocalPath(_options.Variable(variable) is ['/', ..] value ? value : Path.Combine(_options.Home, fallback))
            .Append(Name);

    /// <summary>The lock goes with the descriptor: closing it, or dying, releases it.</summary>
    private sealed class Held(SafeFileHandle directory, SafeFileHandle handle) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            handle.Dispose();
            directory.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
