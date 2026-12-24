using System.Reflection;
using DeviceCloud.Agent.Pc.Cli;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Logging;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.State.Sqlite;
#if WINDOWS
using DeviceCloud.Agent.Pc.Platform.Windows;
#else
using DeviceCloud.Agent.Pc.Platform.Linux;
#endif
using Microsoft.Extensions.Hosting.Systemd;

namespace DeviceCloud.Agent.Pc;

/// <summary><c>run --background</c>: the generic host around the background process of the core.</summary>
public static class AgentHost
{
    public static async Task<int> RunAsync(string[] args)
    {
        // Declared before the host: they are emptied after it has said its last word.
        using var console = new LogQueue(ConsoleOutput(), TimeProvider.System);
        using var logFiles = new LogQueue(new RotatingLog(LogFolder()).Write, TimeProvider.System);
        console.Open();

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSystemd();
        builder.Logging.ClearProviders().AddProvider(new AgentLoggerProvider(console, logFiles));
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(35));
        var allowPrivileged = args.Contains("--allow-privileged");
        builder.Services.AddSingleton<Failure>();
        builder.Services.AddHostedService(sp => new Worker(
            Agent(allowPrivileged, sp.GetRequiredService<ILogger<Worker>>(), logFiles.Open),
            sp.GetRequiredService<IHostApplicationLifetime>(), sp.GetRequiredService<Failure>(),
            sp.GetRequiredService<ILogger<Worker>>()));
        using var host = builder.Build();
        var failure = host.Services.GetRequiredService<Failure>();
        await host.RunAsync();
        // Not 0, so that systemd starts it again, within the limit of the unit.
        return failure.Happened ? 1 : 0;
    }

    private static Action<LogEntry> ConsoleOutput()
    {
        if (!SystemdHelpers.IsSystemdService())
            return entry => Console.Out.WriteLine(RotatingLog.Format(entry));

        // The journal keeps the time; the prefix gives the priority and each entry is one line.
        return entry =>
        {
            var priority = entry.Severity switch
            {
                LogSeverity.Debug => 7,
                LogSeverity.Information => 6,
                LogSeverity.Warning => 4,
                _ => 3,
            };
            Console.Out.WriteLine($"<{priority}>{entry.Source}: {entry.Text.Replace("\n    ", " ", StringComparison.Ordinal)}");
        };
    }

    /// <summary>The command line composed over the same services as the background process.</summary>
    internal static CliContext CliContext()
    {
        // The log file belongs to the background process: the command line only writes to the terminal.
        var (services, options) = Compose(allowPrivileged: false, line => Console.Error.WriteLine(line), () => { });
        var config = services.Environment.Paths.Config;
        var state = services.Environment.Paths.State;
        return new CliContext(services, options, Console.Out, Console.Error)
        {
            OpenClientState = async ct => await SqliteAgentStateStore.OpenClientAsync(state, null, ct),
            Startup = Startup(),
            StartupMechanism = StartupMechanism,
            ReadSecret = SecretInput.ReadAsync,
            SaveServerCa = (pem, ct) => SaveFileAsync(Path.Combine(config.Value, "ca.pem"), pem, ct),
            Executable = Environment.ProcessPath ?? "devicecloud-agent",
            MachineName = Environment.MachineName,
            SigningPublicKey = typeof(AgentHost).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "AgentSigningPublicKey")?.Value,
        };
    }

    private static async Task SaveFileAsync(string path, string content, CancellationToken ct)
    {
        var temporary = path + ".tmp";
        await using (var file = new StreamWriter(PrivateFile.Create(temporary)))
            await file.WriteAsync(content.AsMemory(), ct);
        File.Move(temporary, path, overwrite: true);
    }

    // The single point that knows the startup adapter of each platform.
    private static IStartupRegistration? Startup()
    {
#if WINDOWS
        return new WindowsStartupRegistration();
#else
        return OperatingSystem.IsLinux() ? new LinuxStartupRegistration() : null;
#endif
    }

    private static string? StartupMechanism()
    {
#if WINDOWS
        return new WindowsStartupRegistration().CurrentMechanism() switch
        {
            WindowsStartupMechanism.ScheduledTask => "task",
            WindowsStartupMechanism.RunKey => "run",
            _ => null,
        };
#else
        return null;
#endif
    }

    // With Compose, the only places that know the platform.
    private static ILogFolder LogFolder()
    {
#if WINDOWS
        return new WindowsLogFolder(new WindowsProcessEnvironment().Paths.Logs);
#else
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Publica el agente con un RID de Windows.");
        return new LinuxLogFolder(new LinuxProcessEnvironment().Paths.Logs);
#endif
    }

    private static BackgroundAgent Agent(bool allowPrivileged, ILogger logger, Action started)
    {
        var (services, options) = Compose(allowPrivileged, line => logger.LogInformation("{Line}", line), started);
        return new BackgroundAgent(services, options);
    }

    private static (BackgroundAgentServices Services, BackgroundAgentOptions Options) Compose(
        bool allowPrivileged, Action<string> Log, Action started)
    {
#if WINDOWS
        var environment = new WindowsProcessEnvironment();
        var credentials = new WindowsCredentialStore(environment.Paths.Config, Log);
        var stateFolder = new WindowsCredentialStore(environment.Paths.State, Log);
        var files = new WindowsFileSystem();
        var conditions = new WindowsDeviceConditions();
        var changes = new WindowsChangeWatcher();
        const string platform = "windows";
#else
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Publica el agente con un RID de Windows.");
        var environment = new LinuxProcessEnvironment();
        var credentials = new LinuxCredentialStore(environment.Paths.Config, Log);
        var stateFolder = new LinuxCredentialStore(environment.Paths.State, Log);
        var files = new LinuxFileSystem();
        var conditions = new LinuxDeviceConditions();
        var changes = new LinuxChangeWatcher();
        const string platform = "linux";
#endif
        var version = typeof(AgentHost).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var state = environment.Paths.State;
        var config = environment.Paths.Config;
        return (
            new BackgroundAgentServices(
                environment, credentials, stateFolder, files, files.GetVolumeInfoAsync, conditions,
                async ct => await SqliteAgentStateStore.OpenOwnerAsync(state, null, ct),
                TimeProvider.System, Log)
            {
                ReadServerCa = ct => File.ReadAllTextAsync(Path.Combine(config.Value, "ca.pem"), ct),
                WatchCommands = signalled => Watch(state, signalled, Log),
                Started = started,
                ChangeWatcher = changes,
#if WINDOWS
                TrashBin = new WindowsTrashBin(),
#else
                TrashBin = new LinuxTrashBin(),
#endif
            },
            new BackgroundAgentOptions("DeviceCloud.Agent.Pc", version, platform,
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant())
            { AllowPrivileged = allowPrivileged });
    }

    private static FileSystemWatcher? Watch(LocalPath folder, Action signalled, Action<string> log)
    {
        try
        {
            var watcher = new FileSystemWatcher(folder.Value, CommandSignal.FileName);
            watcher.Changed += (_, _) => signalled();
            watcher.Created += (_, _) => signalled();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception e) when (e is IOException or ArgumentException)
        {
            log($"Sin aviso de órdenes, se consultan periódicamente: {e.Message}");
            return null;
        }
    }

    private sealed class Failure
    {
        public bool Happened { get; set; }
    }

    private sealed class Worker(
        BackgroundAgent agent, IHostApplicationLifetime lifetime, Failure failure, ILogger<Worker> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Off the thread that starts the host.
            await Task.Yield();
            try
            {
                failure.Happened = await agent.RunAsync(stoppingToken) == BackgroundExit.Refused;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // An ordinary stop.
            }
            catch (Exception e)
            {
                failure.Happened = true;
                logger.LogCritical("El agente no puede continuar: {Reason}", SecretRedactor.Redact(e.ToString()));
            }

            // It also ends by itself, with the "stop" command: the process ends with it.
            lifetime.StopApplication();
        }
    }
}
