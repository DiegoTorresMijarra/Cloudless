using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Platform.Linux;

public sealed class LinuxEnvironmentOptions
{
    public string Home { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    public string MachineIdPath { get; init; } = "/etc/machine-id";

    public string BaseDirectory { get; init; } = AppContext.BaseDirectory;
}

public sealed class LinuxProcessEnvironment(LinuxEnvironmentOptions? options = null) : IProcessEnvironment
{
    private readonly LinuxEnvironmentOptions _options = options ?? new();

    public bool IsPrivilegedUser => false;

    public string MachineId => "";

    public AgentPaths Paths
    {
        get
        {
            var home = new LocalPath(_options.Home);
            return new AgentPaths(home, home, home, home);
        }
    }

    public void EnterLowPriority()
    {
    }

    public Task<IAsyncDisposable?> TryAcquireInstanceLockAsync(CancellationToken ct) =>
        Task.FromResult<IAsyncDisposable?>(null);
}
