namespace DeviceCloud.Agent.E2E;

/// <summary>One server (image of the Dockerfile, PostgreSQL, FileSystem blob store) and one published agent for all scenarios.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    private readonly string _work = Directory.CreateTempSubdirectory("dc-e2e-").FullName;
    private ServerStack? _stack;

    public string Url => _stack!.Url;

    public string AgentPath { get; private set; } = "";

    public Api Root => _stack!.Root;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Host.Logs);
        AgentPath = await PublishAgentAsync();
        _stack = await ServerStack.StartAsync("devicecloud-server:agent-e2e");
    }

    /// <summary>An Active user with its own Pwa Session.</summary>
    public Task<Api> CreateUserAsync(string prefix) => _stack!.CreateUserAsync(prefix);

    public async Task DisposeAsync()
    {
        try
        {
            if (_stack is not null) await _stack.DisposeAsync();
        }
        finally
        {
            Directory.Delete(_work, recursive: true);
        }
    }

    private async Task<string> PublishAgentAsync()
    {
        if (Environment.GetEnvironmentVariable("DC_E2E_AGENT") is { Length: > 0 } given)
            return given;
        var output = Path.Combine(_work, "agent");
        // Without build servers: they stay for 15 minutes with the output open, and its end is waited for.
        await CheckAsync("dotnet", ["publish", "src/Agents/DeviceCloud.Agent.Pc", "-c", "Release", "-r", "linux-x64", "--self-contained",
            "--disable-build-servers", "-o", output]);
        return Path.Combine(output, "devicecloud-agent");
    }

    private static async Task<string> CheckAsync(string file, IEnumerable<string> args)
    {
        var (exit, output) = await Host.RunAsync(file, args, timeout: TimeSpan.FromMinutes(20));
        return exit == 0 ? output : throw new InvalidOperationException($"{file} failed ({exit}): {output}");
    }
}
