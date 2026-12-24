using System.Security.Principal;
using DeviceCloud.Agent.Pc.Core.Platform;
using Microsoft.Win32;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>Where the adapter keeps the agent's folders; tests point it elsewhere.</summary>
public sealed class WindowsEnvironmentOptions
{
    public string LocalAppData { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
}

/// <summary>Folders, machine id, instance lock and low priority (agente-pc.md 3.1 and 8.2).</summary>
public sealed class WindowsProcessEnvironment(WindowsEnvironmentOptions? options = null) : IProcessEnvironment
{
    private const int SharingViolation = 32;
    private const int LockViolation = 33;

    private readonly WindowsEnvironmentOptions _options = options ?? new();

    /// <summary>SYSTEM, or an administrator whose token is elevated.</summary>
    public bool IsPrivilegedUser
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public string MachineId
    {
        get
        {
            // The 64-bit view: a 32-bit process would be redirected to a key without the value.
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            return key?.GetValue("MachineGuid") as string
                ?? throw new InvalidOperationException("Windows has no MachineGuid.");
        }
    }

    public AgentPaths Paths
    {
        get
        {
            var local = new LocalPath(_options.LocalAppData);
            var state = local.Append("DeviceCloud").Append("Agent");
            return new AgentPaths(
                state, state, state.Append("logs"), local.Append("Programs").Append("DeviceCloud Agent"));
        }
    }

    /// <summary>Background mode lowers CPU, I/O and memory priority. Refusing it is not an error.</summary>
    public void EnterLowPriority() =>
        _ = Native.SetPriorityClass(Native.GetCurrentProcess(), Native.ProcessModeBackgroundBegin);

    public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Paths.Config;
        Directory.CreateDirectory(folder.Value);
        try
        {
            // No sharing: the lock goes with the handle, also when the process dies.
            var stream = new FileStream(
                folder.Append("agent.lock").Value, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return Task.FromResult<IAsyncDisposable?>(stream);
        }
        catch (IOException e) when ((e.HResult & 0xFFFF) is SharingViolation or LockViolation)
        {
            return Task.FromResult<IAsyncDisposable?>(null);
        }
    }
}
