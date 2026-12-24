using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.State.Sqlite;
#if WINDOWS
using DeviceCloud.Agent.Pc.Platform.Windows;
#else
using DeviceCloud.Agent.Pc.Platform.Linux;
#endif

namespace DeviceCloud.Agent.Pc;

/// <summary><c>run --background</c>: the generic host around the background process of the core.</summary>
public static class AgentHost
{
    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSystemd();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(35));
        var allowPrivileged = args.Contains("--allow-privileged");
        builder.Services.AddSingleton<Refusal>();
        builder.Services.AddHostedService(sp => new Worker(
            Compose(allowPrivileged, sp.GetRequiredService<ILogger<Worker>>()),
            sp.GetRequiredService<IHostApplicationLifetime>(), sp.GetRequiredService<Refusal>()));
        using var host = builder.Build();
        var refusal = host.Services.GetRequiredService<Refusal>();
        await host.RunAsync();
        return refusal.Happened ? 1 : 0;
    }

    // The only place that knows the platform.
    private static BackgroundAgent Compose(bool allowPrivileged, ILogger logger)
    {
        void Log(string line) => logger.LogInformation("{Line}", line);
#if WINDOWS
        var environment = new WindowsProcessEnvironment();
        var credentials = new WindowsCredentialStore(environment.Paths.Config, Log);
        var stateFolder = new WindowsCredentialStore(environment.Paths.State, Log);
        var files = new WindowsFileSystem();
        var conditions = new WindowsDeviceConditions();
        const string platform = "windows";
#else
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Publica el agente con un RID de Windows.");
        var environment = new LinuxProcessEnvironment();
        var credentials = new LinuxCredentialStore(environment.Paths.Config, Log);
        var stateFolder = new LinuxCredentialStore(environment.Paths.State, Log);
        var files = new LinuxFileSystem();
        var conditions = new LinuxDeviceConditions();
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
