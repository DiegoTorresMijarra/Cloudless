namespace DeviceCloud.Agent.Pc.Core.Platform;

public interface IStartupRegistration
{
    Task<StartupRegistrationState> GetStateAsync(CancellationToken ct);

    /// <summary>Idempotent: replaces a previous registration.</summary>
    Task RegisterAsync(LocalPath executable, CancellationToken ct);

    /// <summary>Idempotent.</summary>
    Task UnregisterAsync(CancellationToken ct);
}

public enum StartupRegistrationStatus
{
    NotRegistered,
    Registered,

    /// <summary>Registered but disabled by the user.</summary>
    Disabled,

    /// <summary>This system offers no way to start the agent by itself; registering does nothing.</summary>
    Unavailable,
}

/// <param name="Warning">Text for the user, in Spanish.</param>
public sealed record StartupRegistrationState(StartupRegistrationStatus Status, LocalPath? Executable = null, string? Warning = null);
