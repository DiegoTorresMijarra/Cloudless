using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeviceCloud.Adapters.Identity.OpenIddict;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace DeviceCloud.Contract.Tests.Identity;

/// <summary>One PostgreSQL for the whole class; every harness gets its own empty database.</summary>
public sealed class IdentityProviderPostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    async Task IAsyncLifetime.DisposeAsync() => await _postgres.DisposeAsync();

    public async Task<string> NewDatabaseAsync()
    {
        var name = $"contract_{Guid.NewGuid():N}";
        var result = await _postgres.ExecScriptAsync($"CREATE DATABASE {name};");
        Assert.True(result.ExitCode == 0, result.Stderr);
        return new Npgsql.NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = name }.ConnectionString;
    }
}

/// <summary>The OpenIddict adapter (ADR-0008) passes the contract of <see cref="IIdentityProvider"/> against real PostgreSQL.</summary>
public sealed class OpenIddictIdentityProviderContractTests(IdentityProviderPostgresFixture fixture)
    : IdentityProviderContractTests, IClassFixture<IdentityProviderPostgresFixture>
{
    protected override async Task<IIdentityProviderTestHarness> CreateHarnessAsync(IdentitySettingsSnapshot settings) =>
        await OpenIddictHarness.StartAsync(await fixture.NewDatabaseAsync(), settings);
}

/// <summary>
/// The suite must catch an adapter that breaks the contract: the OpenIddict server with rolling refresh tokens disabled does not
/// rotate, and the rotation case fails with a message that says so.
/// </summary>
public sealed class NonCompliantIdentityProviderTests(IdentityProviderPostgresFixture fixture) : IClassFixture<IdentityProviderPostgresFixture>
{
    [Fact]
    public async Task An_adapter_that_does_not_rotate_refresh_tokens_fails_the_rotation_case()
    {
        await using var harness = await OpenIddictHarness.StartAsync(await fixture.NewDatabaseAsync(), IdentityProviderContractTests.SuiteSettings,
            services => services.AddOpenIddict().AddServer(o => o.DisableRollingRefreshTokens()));

        var failure = await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => IdentityProviderContractTests.RotationCaseAsync(harness));

        Assert.Contains("does not rotate refresh tokens", failure.Message);
    }
}

/// <summary>
/// The Host with the OpenIddict adapter, a <see cref="ManualClock"/>, the <see cref="FakeIdentityGrantService"/> in place of the
/// application and <c>/contract/probe</c>, a resource that only accepts the access tokens the adapter validates.
/// </summary>
internal sealed class OpenIddictHarness : IIdentityProviderTestHarness
{
    internal const string PublicUrl = "https://nube.example.org";
    private const string ProbePath = "/contract/probe";
    internal static readonly Lazy<string> Certificate = new(CreateCertificate);

    private readonly WebApplicationFactory<Program> _factory;

    private readonly string _connectionString;

    private OpenIddictHarness(WebApplicationFactory<Program> factory, string connectionString, IdentitySettingsSnapshot settings, FakeIdentityGrantService grants, ManualClock clock)
    {
        _factory = factory;
        _connectionString = connectionString;
        Settings = settings;
        Grants = grants;
        Clock = clock;
    }

    public IdentitySettingsSnapshot Settings { get; }
    public FakeIdentityGrantService Grants { get; }
    public ManualClock Clock { get; }
    public string AuthorizationPath => "/connect/authorize";
    public string TokenPath => "/connect/token";
    public string PwaClientId => "devicecloud-pwa";
    public string PwaRedirectUri => PublicUrl + "/auth/callback";
    public string DeviceClientId => "devicecloud-agent";
    public string DeviceLinkGrantType => DeviceCloud.Identity.Contracts.IdentityAuthentication.DeviceLinkCodeGrantType;

    public static Task<OpenIddictHarness> StartAsync(string connectionString, IdentitySettingsSnapshot settings, Action<IServiceCollection>? configure = null)
    {
        var grants = new FakeIdentityGrantService();
        var clock = new ManualClock();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", connectionString);
            b.UseSetting("Storage:BlobStore:FileSystem:RootPath", Path.Combine(Path.GetTempPath(), "dc-contract-blobs", Guid.NewGuid().ToString("N")));
            b.UseSetting("DataProtection:CertificatePath", Certificate.Value);
            b.UseSetting("Identity:PublicUrls:0", PublicUrl);
            b.UseSetting("Identity:Argon2:MemoryKiB", "19456");
            b.UseSetting("Identity:Argon2:Iterations", "2");
            b.UseSetting("Identity:RateLimitPerMinute", "1000");
            b.UseSetting("Identity:AccessTokenLifetime", Format(settings.AccessTokenLifetime));
            b.UseSetting("Identity:PwaRefreshLifetime", Format(settings.PwaRefreshLifetime));
            b.UseSetting("Identity:DeviceRefreshLifetime", Format(settings.DeviceRefreshLifetime));
            b.UseSetting("Identity:RefreshReuseLeeway", Format(settings.RefreshReuseLeeway));
            b.UseSetting("Identity:DeviceRefreshReuseLeeway", Format(settings.DeviceRefreshReuseLeeway));
            b.ConfigureServices(services =>
            {
                services.AddSingleton<IIdentityGrantService>(grants); // last registration wins: the adapter asks the fake
                services.AddTransient<IStartupFilter, ProbeEndpoint>();
                configure?.Invoke(services);
                services.AddSingleton<TimeProvider>(clock);
            });
        });
        _ = factory.Server; // starts the Host: migrations, keys and first-party clients
        return Task.FromResult(new OpenIddictHarness(factory, connectionString, settings, grants, clock));
    }

    private static string Format(TimeSpan value) => value.ToString("c", CultureInfo.InvariantCulture);

    public HttpClient Client() =>
        _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

    public async Task<HttpClient> SignedInBrowserAsync(SessionSubject subject)
    {
        var userName = "u" + Guid.NewGuid().ToString("N")[..12];
        Grants.AcceptLogin(userName, subject);
        var browser = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
            BaseAddress = new Uri("https://localhost"),
        });
        var login = await browser.PostAsJsonAsync("/api/auth/login", new { userName, password = "contraseña de prueba" });
        Assert.True(login.StatusCode == HttpStatusCode.NoContent, $"The harness could not sign in: {(int)login.StatusCode}.");
        return browser;
    }

    public async Task<HttpStatusCode> CallApiAsync(string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ProbePath);
        request.Headers.Authorization = new("Bearer", accessToken);
        using var response = await Client().SendAsync(request);
        return response.StatusCode;
    }

    public async Task<T> UseProviderAsync<T>(Func<IIdentityProvider, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IIdentityProvider>());
    }

    /// <summary>
    /// Disposing the Host does not close the idle connections of its Npgsql pool (they live 5 minutes) and every harness has its own database, so they
    /// pile up until <c>max_connections</c> ("too many clients"). The pool is cleared, as <c>OidcTestHost</c> does.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        using var connection = new Npgsql.NpgsqlConnection(_connectionString);
        Npgsql.NpgsqlConnection.ClearPool(connection);
    }

    private sealed class ProbeEndpoint : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseRouting();
            app.UseEndpoints(e => e.MapGet(ProbePath, async (HttpContext http) =>
            {
                var result = await http.AuthenticateAsync(OpenIddictIdentity.ValidationScheme);
                return result.Succeeded ? Results.Ok() : Results.StatusCode(StatusCodes.Status401Unauthorized);
            }));
        };
    }

    /// <summary>The Host refuses to start without the certificate of the Data Protection ring (ADR-0046): a throw-away one.</summary>
    private static string CreateCertificate()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dc-contract-cert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=DeviceCloud Data Protection", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(100));
        var path = Path.Combine(dir, "dataprotection.pfx");
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx));
        return path;
    }
}
