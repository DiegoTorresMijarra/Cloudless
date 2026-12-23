namespace DeviceCloud.Agent.Pc.Core.State;

/// <summary>The state cannot be opened because of the environment (permissions, disk, lock); nothing is set aside.</summary>
public sealed class AgentStateUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The state was written by a newer agent. It is left untouched.</summary>
public sealed class AgentStateTooNewException(int stateVersion, int agentVersion)
    : Exception($"El agente es más antiguo que su estado local (esquema {stateVersion}; este agente admite hasta {agentVersion}). Instala la versión más reciente.")
{
    public int StateVersion { get; } = stateVersion;

    public int AgentVersion { get; } = agentVersion;
}
