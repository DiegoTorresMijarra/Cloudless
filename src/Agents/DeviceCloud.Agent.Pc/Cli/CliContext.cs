using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>Exit codes of the CLI (agente-pc.md 8.3).</summary>
public static class CliExit
{
    public const int Ok = 0;
    public const int Usage = 1;
    public const int Server = 2;
    public const int Busy = 3;
    public const int Relink = 4;
    public const int ProtocolUnsupported = 5;
    public const int RestoreFailed = 6;
    public const int Interrupted = 130;
}

/// <summary>What an order of the CLI works with: the adapters of the agent and the console.</summary>
public sealed record CliContext(BackgroundAgentServices Services, BackgroundAgentOptions Options, TextWriter Out, TextWriter Error)
{
    /// <summary>The state as a client of the process that owns it.</summary>
    public required Func<CancellationToken, Task<IAgentStateStore>> OpenClientState { get; init; }

    /// <summary>Null when this platform cannot register the agent to start with the session yet.</summary>
    public IStartupRegistration? Startup { get; init; }

    /// <summary>How Windows starts the agent: "task" or "run"; null elsewhere or when it is not registered.</summary>
    public Func<string?>? StartupMechanism { get; init; }

    /// <summary>Reads a secret without echoing it; a plain line when the input is redirected.</summary>
    public Func<CancellationToken, Task<string?>> ReadSecret { get; init; } = _ => Task.FromResult<string?>(null);

    /// <summary>Keeps the certificate of the server next to the credential, private to this user.</summary>
    public Func<string, CancellationToken, Task> SaveServerCa { get; init; } = (_, _) => Task.CompletedTask;

    public string Executable { get; init; } = Environment.ProcessPath ?? "";

    public string MachineName { get; init; } = Environment.MachineName;

    public string? SigningPublicKey { get; init; }

    /// <summary>Folder that relative paths of the command line start from.</summary>
    public string CurrentDirectory { get; init; } = Environment.CurrentDirectory;

    /// <summary>Zone of the dates typed and shown.</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;

    /// <summary>How long a background process has to take an order before it is taken for a CLI in the foreground.</summary>
    public TimeSpan BackgroundAnswer { get; init; } = TimeSpan.FromSeconds(15);
}
