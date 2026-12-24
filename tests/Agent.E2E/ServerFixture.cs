using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Testcontainers.PostgreSql;

namespace DeviceCloud.Agent.E2E;

/// <summary>One server (image of the Dockerfile, PostgreSQL, FileSystem blob store) and one published agent for all scenarios.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    // An image already built (DC_E2E_SERVER_IMAGE) is used as it is; otherwise the Dockerfile is built.
    private static readonly string? Given = Environment.GetEnvironmentVariable("DC_E2E_SERVER_IMAGE") is { Length: > 0 } i ? i : null;
    private static readonly string Image = Given ?? "devicecloud-server:agent-e2e";
    private const string SuperPassword = "Caballo-correcto-grapa-2026";

    private readonly string _work = Directory.CreateTempSubdirectory("dc-e2e-").FullName;
    private INetwork? _network;
    private PostgreSqlContainer? _postgres;
    private IContainer? _server;

    public string Url { get; private set; } = "";

    public string AgentPath { get; private set; } = "";

    public Api Root { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Host.Logs);
        AgentPath = await PublishAgentAsync();
        if (Given is null)
            await BuildImageAsync();
        var certificate = await CreateCertificateAsync();

        _network = new NetworkBuilder().Build();
        _postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithNetwork(_network).WithNetworkAliases("postgres")
            .WithDatabase("devicecloud").WithUsername("devicecloud").WithPassword("e2e-only")
            .Build();
        await _postgres.StartAsync();

        var port = Host.FreePort();
        Url = $"http://localhost:{port}";
        _server = new ContainerBuilder(Image)
            .WithNetwork(_network)
            .WithPortBinding(port, 8080)
            .WithEnvironment("ConnectionStrings__DeviceCloud", "Host=postgres;Database=devicecloud;Username=devicecloud;Password=e2e-only")
            .WithEnvironment("Ingest__Staging__RootPath", "/var/lib/devicecloud/staging")
            .WithEnvironment("Storage__DataPath", "/var/lib/devicecloud/data")
            .WithEnvironment("Storage__BlobStore__Provider", "FileSystem")
            .WithEnvironment("Storage__BlobStore__FileSystem__RootPath", "/var/lib/devicecloud/data/blobs")
            .WithEnvironment("Identity__PublicUrls__0", Url)
            .WithEnvironment("Identity__RateLimitPerMinute", "1000")
            .WithEnvironment("Ingest__InteractiveTusRequestsPerMinute", "60000")
            .WithEnvironment("DataProtection__CertificatePath", "/run/secrets/dataprotection_cert")
            .WithResourceMapping(await File.ReadAllBytesAsync(certificate), "/run/secrets/dataprotection_cert")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8080).ForPath("/health")))
            .Build();
        await _server.StartAsync();
        await SetUpSuperadminAsync();
    }

    /// <summary>An Active user with its own Pwa Session.</summary>
    public async Task<Api> CreateUserAsync(string prefix)
    {
        var name = $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}";
        var created = await Root.PostAsync("/api/admin/users", new { userName = name, displayName = name, role = "user" });
        var invitation = new Uri(created.GetProperty("invitationUrl").GetString()!).Fragment.TrimStart('#');
        await Api.Anonymous(Url).PostAsync("/api/invitations/accept", new { token = invitation, password = SuperPassword });
        var api = await Api.LoginAsync(Url, name, SuperPassword);
        api.UserId = created.GetProperty("user").GetProperty("id").GetGuid();
        return api;
    }

    public async Task DisposeAsync()
    {
        try
        {
            if (_server is not null)
            {
                var (stdout, stderr) = await _server.GetLogsAsync();
                await File.WriteAllTextAsync(Path.Combine(Host.Logs, "server.log"), Host.Redact(stdout + stderr));
            }
        }
        finally
        {
            if (_server is not null) await _server.DisposeAsync();
            if (_postgres is not null) await _postgres.DisposeAsync();
            if (_network is not null) await _network.DisposeAsync();
            Directory.Delete(_work, recursive: true);
        }
    }

    private async Task SetUpSuperadminAsync()
    {
        var (stdout, stderr) = await _server!.GetLogsAsync();
        var code = System.Text.RegularExpressions.Regex.Matches(stdout + stderr, "Installation code: ([0-9A-Z-]{14})")[^1].Groups[1].Value;
        await Api.Anonymous(Url).PostAsync("/api/setup",
            new { installationCode = code, userName = "e2e-root", displayName = "Root", password = SuperPassword });
        Root = await Api.LoginAsync(Url, "e2e-root", SuperPassword);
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

    private static async Task BuildImageAsync()
    {
        var build = new List<string> { "build", "-q", "-f", "src/Server/DeviceCloud.Host/Dockerfile", "--build-arg", "VERSION=0.0.0-e2e", "-t", Image };
        if (Environment.GetEnvironmentVariable("EXTRA_CA_DIR") is { Length: > 0 } ca)
            build.AddRange(["--build-context", $"extra-ca={ca}"]);
        build.Add(".");
        await CheckAsync("docker", build);
    }

    private async Task<string> CreateCertificateAsync()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_work, "certificate")).FullName;
        // The container writes as the user of the tests, so that they can read the file back.
        var user = $"{(await CheckAsync("id", ["-u"])).Trim()}:{(await CheckAsync("id", ["-g"])).Trim()}";
        await CheckAsync("docker", ["run", "--rm", "--network", "none", "--user", user, "-v", $"{folder}:/out", Image,
            "keyring", "create-certificate", "--out", "/out/dataprotection.pfx"]);
        return Path.Combine(folder, "dataprotection.pfx");
    }

    private static async Task<string> CheckAsync(string file, IEnumerable<string> args)
    {
        var (exit, output) = await Host.RunAsync(file, args, timeout: TimeSpan.FromMinutes(20));
        return exit == 0 ? output : throw new InvalidOperationException($"{file} failed ({exit}): {output}");
    }
}
