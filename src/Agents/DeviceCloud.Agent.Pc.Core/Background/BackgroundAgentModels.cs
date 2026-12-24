using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Core.Background;

/// <summary>Everything the background process is composed of (agente-pc.md 3.1 and 8.2).</summary>
public sealed record BackgroundAgentServices(
    IProcessEnvironment Environment,
    ICredentialStore Credentials,
    ICredentialStore StateFolder,
    IFileSystem Files,
    Func<LocalPath, CancellationToken, Task<VolumeInfo>> VolumeOf,
    IDeviceConditions Conditions,
    Func<CancellationToken, Task<IAgentStateStore>> OpenState,
    TimeProvider Time,
    Action<string> Log)
{
    /// <summary>The PEM of the server's own authority, kept next to the credential.</summary>
    public Func<CancellationToken, Task<string>>? ReadServerCa { get; init; }

    /// <summary>Calls back when the CLI signals a new command; without it the queue is only polled.</summary>
    public Func<Action, IDisposable?>? WatchCommands { get; init; }

    /// <summary>Speeds up the scans; without it every scan is a full one.</summary>
    public IChangeWatcher? ChangeWatcher { get; init; }

    /// <summary>Where a restore that overwrites leaves what was there.</summary>
    public ITrashBin? TrashBin { get; init; }

    /// <summary>Orders that need no connection with the server: link and unlink.</summary>
    public IReadOnlyList<ILocalCommandHandler> CommandHandlers { get; init; } = [];

    /// <summary>Runs once this process is the only one of the user: from here it may write its log files.</summary>
    public Action? Started { get; init; }
}

/// <summary>
/// Carries out one kind of local command, with or without a connection. It is called again in each poll while the command stays queued or
/// running, so it moves the command to its final state itself.
/// </summary>
public interface ILocalCommandHandler
{
    LocalCommandKind Kind { get; }

    Task HandleAsync(LocalCommand command, CancellationToken cancellationToken);
}

public sealed record BackgroundAgentOptions(string Product, string Version, string Platform, string Architecture)
{
    public bool AllowPrivileged { get; init; }

    public TimeSpan InstanceLockPollInterval { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan CommandPollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long an orderly stop waits for the current PATCH or batch before cutting it.</summary>
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>First pause after an unexpected failure; it doubles up to five minutes.</summary>
    public TimeSpan RetryPause { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan UpdateCheckInterval { get; init; } = TimeSpan.FromHours(24);

    public SchedulerOptions Scheduler { get; init; } = new();

    public RunOptions Run { get; init; } = new();
}

public enum BackgroundExit
{
    Stopped,

    /// <summary>A startup check failed: nothing was done.</summary>
    Refused,
}

/// <summary>Arguments of a run-now command; without a name, every enabled job.</summary>
public sealed record RunNowArgs(string? Job = null);

/// <summary>Touched by the CLI after writing a command, next to the state database.</summary>
public static class CommandSignal
{
    public const string FileName = "commands.signal";
}
