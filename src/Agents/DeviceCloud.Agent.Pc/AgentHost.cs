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
        builder.Services.AddSingleton<Refusal>();
        builder.Services.AddHostedService(sp => new Worker(
            Compose(allowPrivileged, sp.GetRequiredService<ILogger<Worker>>(), logFiles.Open),
            sp.GetRequiredService<IHostApplicationLifetime>(), sp.GetRequiredService<Refusal>()));
        using var host = builder.Build();
        var refusal = host.Services.GetRequiredService<Refusal>();
        await host.RunAsync();
        return refusal.Happened ? 1 : 0;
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

    private static BackgroundAgent Compose(bool allowPrivileged, ILogger logger, Action started)
    {
        void Log(string line) => logger.LogInformation("{Line}", line);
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
        return new BackgroundAgent(
            new BackgroundAgentServices(
                environment, credentials, stateFolder, files, files.GetVolumeInfoAsync, conditions,
                async ct => await SqliteAgentStateStore.OpenOwnerAsync(state, null, ct),
                TimeProvider.System, Log)
            {
                ReadServerCa = ct => File.ReadAllTextAsync(Path.Combine(config.Value, "ca.pem"), ct),
                WatchCommands = signalled => Watch(state, signalled, Log),
                Started = started,
                ChangeWatcher = changes,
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

    private sealed class Refusal
    {
        public bool Happened { get; set; }
    }

    private sealed class Worker(BackgroundAgent agent, IHostApplicationLifetime lifetime, Refusal refusal) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Off the thread that starts the host.
            await Task.Yield();
            if (await agent.RunAsync(stoppingToken) == BackgroundExit.Refused)
            {
                refusal.Happened = true;
                lifetime.StopApplication();
            }
        }
    }
}
