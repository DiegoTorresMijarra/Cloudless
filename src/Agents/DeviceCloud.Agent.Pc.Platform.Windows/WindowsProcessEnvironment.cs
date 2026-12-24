using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Windows;

/// <summary>Where the adapter keeps the agent's folders; tests point it elsewhere.</summary>
public sealed class WindowsEnvironmentOptions
{
    public string LocalAppData { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
}

/// <summary>Folders, machine id, instance lock and low priority (agente-pc.md 3.1 and 8.2).</summary>
public sealed class WindowsProcessEnvironment(WindowsEnvironmentOptions? options = null) : IProcessEnvironment
{
    public bool IsPrivilegedUser => throw new NotImplementedException();

    public string MachineId => throw new NotImplementedException(options?.LocalAppData);

    public AgentPaths Paths => throw new NotImplementedException();

    public void EnterLowPriority() => throw new NotImplementedException();

    public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct) => throw new NotImplementedException();
}
