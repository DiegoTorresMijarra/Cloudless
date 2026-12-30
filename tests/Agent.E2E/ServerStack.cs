using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Testcontainers.PostgreSql;

namespace DeviceCloud.Agent.E2E;

/// <summary>
/// A server from the image of the Dockerfile with its PostgreSQL and a FileSystem blob store, already set up.
/// Shared by the end-to-end suite of the agent and the MCP contract suite of tests/Contracts.
/// </summary>
public sealed class ServerStack : IAsyncDisposable
{
    public const string Password = "Caballo-correcto-grapa-2026";

    // An image already built (DC_E2E_SERVER_IMAGE) is used as it is; otherwise the Dockerfile is built, once per process.
    private static readonly string? Given = Environment.GetEnvironmentVariable("DC_E2E_SERVER_IMAGE") is { Length: > 0 } i ? i : null;
    private static readonly SemaphoreSlim Building = new(1, 1);
    private static string? _built;

    private INetwork? _network;
    private PostgreSqlContainer? _postgres;
    private IContainer? _server;

    public string Url { get; private set; } = "";

    public Api Root { get; private set; } = null!;

    public static async Task<ServerStack> StartAsync(string tag, IReadOnlyDictionary<string, string>? settings = null)
    {
        var stack = new ServerStack();
        try
        {
            await stack.RunAsync(await ImageAsync(tag), settings ?? new Dictionary<string, string>());
            return stack;
        }
        catch
        {
            await stack.DisposeAsync();
            throw;
        }
    }

    /// <summary>An Active user with its own Pwa Session.</summary>
    public async Task<Api> CreateUserAsync(string prefix)
    {
        var name = $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}";
        var created = await Root.PostAsync("/api/admin/users", new { userName = name, displayName = name, role = "user" });
        var invitation = new Uri(created.GetProperty("invitationUrl").GetString()!).Fragment.TrimStart('#');
        await Api.Anonymous(Url).PostAsync("/api/invitations/accept", new { token = invitation, password = Password });
        var api = await Api.LoginAsync(Url, name, Password);
        api.UserId = created.GetProperty("user").GetProperty("id").GetGuid();
        api.UserName = name;
        return api;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_server is not null)
            {
                var (stdout, stderr) = await _server.GetLogsAsync();
                Directory.CreateDirectory(Host.Logs);
                await File.WriteAllTextAsync(Path.Combine(Host.Logs, $"server-{new Uri(Url).Port}.log"), Host.Redact(stdout + stderr));
            }
        }
        finally
        {
            if (_server is not null) await _server.DisposeAsync();
            if (_postgres is not null) await _postgres.DisposeAsync();
            if (_network is not null) await _network.DisposeAsync();
        }
    }

    private async Task RunAsync(string image, IReadOnlyDictionary<string, string> settings)
    {
        var certificate = await CreateCertificateAsync(image);
        _network = new NetworkBuilder().Build();
        _postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithNetwork(_network).WithNetworkAliases("postgres")
            .WithDatabase("devicecloud").WithUsername("devicecloud").WithPassword("e2e-only")
            .Build();
        await _postgres.StartAsync();

        var port = Host.FreePort();
        Url = $"http://localhost:{port}";
        var builder = new ContainerBuilder(image)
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
            .WithResourceMapping(certificate, "/run/secrets/dataprotection_cert")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8080).ForPath("/health")));
        foreach (var (name, value) in settings)
            builder = builder.WithEnvironment(name, value);
        _server = builder.Build();
        await _server.StartAsync();

        var (stdout, stderr) = await _server.GetLogsAsync();
        var code = System.Text.RegularExpressions.Regex.Matches(stdout + stderr, "Installation code: ([0-9A-Z-]{14})")[^1].Groups[1].Value;
        await Api.Anonymous(Url).PostAsync("/api/setup",
            new { installationCode = code, userName = "e2e-root", displayName = "Root", password = Password });
        Root = await Api.LoginAsync(Url, "e2e-root", Password);
        Root.UserName = "e2e-root";
    }

    private static async Task<string> ImageAsync(string tag)
    {
        if (Given is not null)
            return Given;
        await Building.WaitAsync();
        try
        {
            if (_built is null)
            {
                var build = new List<string> { "build", "-q", "-f", "src/Server/DeviceCloud.Host/Dockerfile", "--build-arg", "VERSION=0.0.0-e2e", "-t", tag };
                if (Environment.GetEnvironmentVariable("EXTRA_CA_DIR") is { Length: > 0 } ca)
                    build.AddRange(["--build-context", $"extra-ca={ca}"]);
                build.Add(".");
                await CheckAsync("docker", build);
                _built = tag;
            }

            return _built;
        }
        finally
        {
            Building.Release();
        }
    }

    private static async Task<byte[]> CreateCertificateAsync(string image)
    {
        var folder = Directory.CreateTempSubdirectory("dc-e2e-cert-");
        try
        {
            // The container writes as the user of the tests, so that they can read the file back.
            var user = $"{(await CheckAsync("id", ["-u"])).Trim()}:{(await CheckAsync("id", ["-g"])).Trim()}";
            await CheckAsync("docker", ["run", "--rm", "--network", "none", "--user", user, "-v", $"{folder.FullName}:/out", image,
                "keyring", "create-certificate", "--out", "/out/dataprotection.pfx"]);
            return await File.ReadAllBytesAsync(Path.Combine(folder.FullName, "dataprotection.pfx"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task<string> CheckAsync(string file, IEnumerable<string> args)
    {
        var (exit, output) = await Host.RunAsync(file, args, timeout: TimeSpan.FromMinutes(20));
        return exit == 0 ? output : throw new InvalidOperationException($"{file} failed ({exit}): {output}");
    }
}
