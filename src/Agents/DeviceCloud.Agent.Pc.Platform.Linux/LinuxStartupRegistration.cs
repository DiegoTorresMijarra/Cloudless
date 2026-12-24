using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

/// <summary>What <c>systemctl</c> answered.</summary>
public sealed record SystemctlResult(int ExitCode, string Output);

/// <summary>Where the units live and how <c>systemctl</c> is run; tests point these elsewhere.</summary>
public sealed class LinuxStartupOptions
{
    public string Home { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>The unit that the <c>.deb</c> installs.</summary>
    public string SystemUnitPath { get; init; } = "/usr/lib/systemd/user/devicecloud-agent.service";

    public string SystemctlPath { get; init; } = "systemctl";

    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Replaces <c>systemctl</c>; null means that it could not be run.</summary>
    public Func<IReadOnlyList<string>, CancellationToken, Task<SystemctlResult?>>? Systemctl { get; init; }
}

/// <summary>A unit of <c>systemd --user</c> (agente-pc.md 2.4 and 11.2).</summary>
public sealed class LinuxStartupRegistration(LinuxStartupOptions? options = null) : IStartupRegistration
{
    private readonly LinuxStartupOptions _options = options ?? new();

    public Task<StartupRegistrationState> GetStateAsync(CancellationToken ct) =>
        Task.FromResult(new StartupRegistrationState(StartupRegistrationStatus.NotRegistered));

    public Task RegisterAsync(LocalPath executable, CancellationToken ct) => Task.CompletedTask;

    public Task UnregisterAsync(CancellationToken ct) => Task.CompletedTask;
}
