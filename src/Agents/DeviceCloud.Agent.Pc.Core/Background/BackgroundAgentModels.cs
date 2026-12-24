using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.Restore;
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

/// <summary>The arguments of a <c>restore</c> order. Without <see cref="Folder"/> it restores in place.</summary>
public sealed record RestoreArgs(
    string Path, string? Root = null, Guid? VersionId = null, string? At = null, bool IncludeTrash = false, string? Folder = null,
    bool Overwrite = false, bool DryRun = false, bool List = false);

/// <summary>How a <c>restore</c> order ended: the exit code of the command and, if it could not run, why.</summary>
public sealed record RestoreResult(int Exit, string? Error = null);

/// <summary>One line of the output of a <c>restore</c> order: an error, a listed entry or Version, or a restored item.</summary>
public sealed record RestoreLine
{
    public string? Error { get; init; }
    public string? Path { get; init; }
    public IReadOnlyList<string>? Roots { get; init; }
    public Guid? VersionId { get; init; }
    public bool IsFolder { get; init; }
    public long? Size { get; init; }
    public DateTimeOffset? Modified { get; init; }
    public DateTimeOffset? Uploaded { get; init; }
    public bool Current { get; init; }
    public bool Trashed { get; init; }
    public string? LocalPath { get; init; }
    public RestoreItemState? State { get; init; }
    public string? Reason { get; init; }
    public ReplacedFileLocation? Replaced { get; init; }
    public string? ReplacedPath { get; init; }
    public bool Unchanged { get; init; }
}

/// <summary>The files in the state folder that carry the output of the <c>restore</c> orders to the command line.</summary>
public static class RestoreFiles
{
    public const string Pattern = "restore-*.jsonl*";

    public static string Output(LocalPath stateFolder, Guid commandId) =>
        System.IO.Path.Combine(stateFolder.Value, $"restore-{commandId}.jsonl");

    /// <summary>The configuration key that is set while the order runs.</summary>
    public static string RunningKey(Guid commandId) => $"restore:{commandId}";
}
