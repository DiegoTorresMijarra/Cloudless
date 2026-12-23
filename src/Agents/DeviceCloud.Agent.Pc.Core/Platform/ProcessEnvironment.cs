namespace DeviceCloud.Agent.Pc.Core.Platform;

public interface IProcessEnvironment
{
    void EnterLowPriority();

    /// <summary>Null if another process of this user holds it (<c>agent.lock</c> next to the credential).</summary>
    Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct);

    /// <summary>root, SYSTEM or elevated administrator.</summary>
    bool IsPrivilegedUser { get; }

    /// <summary><c>/etc/machine-id</c> or <c>MachineGuid</c>.</summary>
    string MachineId { get; }

    AgentPaths Paths { get; }
}

/// <summary>Folders of agente-pc.md 3.1.</summary>
public sealed record AgentPaths(LocalPath State, LocalPath Config, LocalPath Logs, LocalPath Binaries);
