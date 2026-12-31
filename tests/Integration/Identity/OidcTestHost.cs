using DeviceCloud.Identity.Contracts;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;
using Xunit;
using DomainRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Host of the 0022 tests. With <c>harness</c> it also enables the client credentials grant, which the product does not
/// offer, so tests can mint access tokens with any <c>dc_*</c> claim, and maps <c>/test/principal</c>, a protected endpoint
/// that returns the <c>CurrentPrincipal</c> (the harness of the Gherkin scenarios).
/// </summary>
internal sealed class OidcTestHost : IAsyncDisposable
{
    public const string HarnessTokenPath = "/test/token";
    public const string MinterClient = "test-minter";
    public const string MinterSecret = "test-minter-secret";

    public WebApplicationFactory<Program> Factory { get; }

    private readonly string _connectionString;

    public string ConnectionString => _connectionString;

    private OidcTestHost(WebApplicationFactory<Program> factory, string connectionString)
    {
        Factory = factory;
        _connectionString = connectionString;
    }

    public static async Task<OidcTestHost> StartAsync(string connectionString, bool harness = true, string? certificatePath = null,
        string[]? publicUrls = null, IReadOnlyDictionary<string, string>? settings = null, TimeProvider? clock = null,
        ILoggerProvider? logProvider = null, Action<IServiceCollection>? configureServices = null, bool kestrel = false)
    {
        publicUrls ??= ["https://nube.example.org", "http://192.168.1.10:8080"];
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", connectionString);
            b.UseTemporaryBlobRoot();
            b.UseSetting("Ingest:Staging:RootPath", TemporaryBlobRoot.NewPath()); // the default, /data, needs root
            b.UseDataProtectionCertificate(certificatePath);
            for (var i = 0; i < publicUrls.Length; i++)
                b.UseSetting($"Identity:PublicUrls:{i}", publicUrls[i]);
            b.UseSetting("Identity:Argon2:MemoryKiB", "19456");
            b.UseSetting("Identity:Argon2:Iterations", "2");
            foreach (var (key, value) in settings ?? new Dictionary<string, string>())
                b.UseSetting(key, value);
            if (logProvider is not null)
                b.ConfigureLogging(l => l.AddProvider(logProvider));
            if (harness)
                b.ConfigureServices(AddHarness);
            if (configureServices is not null)
                b.ConfigureServices(configureServices);
            if (clock is not null)
                b.ConfigureServices(services => services.AddSingleton(clock)); // last registration wins: OpenIddict, Identity and the audit use it
        });
        if (kestrel)
        {
            factory.UseKestrel(0); // a real server: TestServer does not apply Kestrel's limits
            factory.StartServer();
        }
        else
        {
            _ = factory.Server; // starts the Host: migrations, keys and clients
        }
        var host = new OidcTestHost(factory, connectionString);
        if (harness)
            await host.EnsureMinterAsync();
        return host;
    }

    private static void AddHarness(IServiceCollection services)
    {
        services.AddOpenIddict().AddServer(o =>
        {
            o.AllowClientCredentialsFlow();
            // A second token endpoint, only in the harness: passthrough sends it to /test/token, below. /connect/token stays the product one.
            o.SetTokenEndpointUris("/connect/token", HarnessTokenPath);
        });
        services.AddTransient<IStartupFilter, HarnessEndpoints>();
    }

    private sealed class HarnessEndpoints : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(e => e.MapGet("/test/principal", (ICurrentPrincipalAccessor accessor) => Results.Text(System.Text.Json.JsonSerializer.Serialize(accessor.Current, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }), "application/json")).RequireCurrentPrincipal());
            app.UseEndpoints(e => e.MapPost(HarnessTokenPath, (Delegate)MintEndpoint));
            app.UseEndpoints(e => e.MapGet("/test/interactive", () => Results.Ok(new { ok = true })).RequireInteractiveSession("test.interactive"));
        };
    }

    private static async Task<IResult> MintEndpoint(HttpContext http)
    {
        var request = http.GetOpenIddictServerRequest()!;
        if (!request.IsClientCredentialsGrantType())
            return Results.BadRequest();

        var identity = new ClaimsIdentity("test", Claims.Name, Claims.Role);
        foreach (var name in new[] { Claims.Subject, "dc_role", "dc_kind", "dc_device", "dc_session", "dc_stamp", "dc_grant" })
            if ((string?)request[name] is { Length: > 0 } value)
                identity.AddClaim(new Claim(name, value).SetDestinations(Destinations.AccessToken));

        var principal = new ClaimsPrincipal(identity);
        if ((string?)request["dc_kind"] == "oauth_client")
            principal.SetScopes("dc.api"); // as every access token of a third-party client that reaches the API (identity.md 6.8)
        if ((string?)request["authorization"] is { Length: > 0 } authorization)
            principal.SetAuthorizationId(authorization); // the real Session (EnsureSessionAsync): OpenIddict validates its entry
        if ((string?)request["lifetime"] is { Length: > 0 } seconds)
            principal.SetAccessTokenLifetime(TimeSpan.FromSeconds(int.Parse(seconds)));
        await Task.CompletedTask;
        return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private async Task EnsureMinterAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        if (await manager.FindByClientIdAsync(MinterClient) is not null)
            return;
        await manager.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = MinterClient,
            ClientSecret = MinterSecret,
            Permissions = { Permissions.Endpoints.Token, Permissions.GrantTypes.ClientCredentials },
        });
    }

    public HttpClient Client(bool followRedirects = false) =>
        // ClientOptions.BaseAddress is http://localhost over TestServer and the address of the server over Kestrel.
        Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = followRedirects, BaseAddress = Factory.ClientOptions.BaseAddress });

    /// <summary>
    /// An access token whose claims the test chooses (dc_kind, dc_device...). By default it is a valid token of this server: the
    /// user exists (Active, created with <paramref name="role"/> when it does not), the token carries its <c>dc_stamp</c>, its
    /// Session is a real authorization entry (with <paramref name="sessionId"/> as id) and a Device Session has its Device, whose
    /// credential is that Session. <paramref name="withStamp"/> and <paramref name="withSession"/> remove a piece (final review of E1).
    /// </summary>
    public async Task<string> MintAsync(string? kind, Guid? userId = null, Guid? deviceId = null, Guid? sessionId = null,
        string role = "user", int? lifetimeSeconds = null, string? baseAddress = null, bool withStamp = true, bool withSession = true,
        bool withGrant = true)
    {
        var user = userId ?? Guid.NewGuid();
        var session = sessionId ?? Guid.NewGuid();
        var stamp = await EnsureUserAsync(user, role);
        // A third-party Session is only accepted under a live grant (identity.md 15).
        var grant = kind == "oauth_client" && withGrant ? await SeedGrantAsync(user, MinterClient) : (Guid?)null;
        if (withSession)
            await EnsureSessionAsync(user, session, kind, deviceId);

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = MinterClient,
            ["client_secret"] = MinterSecret,
            ["sub"] = user.ToString(),
            ["dc_role"] = role,
            ["dc_session"] = session.ToString(),
        };
        if (kind is not null) form["dc_kind"] = kind;
        if (grant is not null) form["dc_grant"] = grant.Value.ToString();
        if (deviceId is not null) form["dc_device"] = deviceId.ToString()!;
        if (withStamp) form["dc_stamp"] = stamp;
        if (withSession) form["authorization"] = session.ToString();
        if (lifetimeSeconds is not null) form["lifetime"] = lifetimeSeconds.Value.ToString();

        using var response = await ClientAt(baseAddress).PostAsync(HarnessTokenPath, new FormUrlEncodedContent(form));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("access_token").GetString()!;
    }

    /// <summary>The live grant of the pair, creating it over <paramref name="nodes"/> (by default one folder that does not exist) when there is none.</summary>
    public async Task<Guid> SeedGrantAsync(Guid user, string clientId, params Guid[] nodes)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var grants = scope.ServiceProvider.GetRequiredService<IClientGrantRepository>();
        if (await grants.GetActiveAsync(new UserId(user), clientId, CancellationToken.None) is { } existing)
            return existing.Id.Value;
        var grant = ClientGrant.Create(ClientGrantId.New(), new UserId(user), clientId, nodes is { Length: > 0 } ? nodes : [Guid.NewGuid()], ["read"],
            ["openid", "profile", "offline_access", "dc.api"], requireOutOfBandApproval: false, maxNodes: 50, DateTimeOffset.UtcNow);
        Assert.True(await grants.AddAsync(grant, CancellationToken.None));
        return grant.Id.Value;
    }

    private async Task<string> EnsureUserAsync(Guid id, string role)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        if (await users.GetAsync(new UserId(id), CancellationToken.None) is { } existing)
            return existing.SecurityStamp;
        var now = DateTimeOffset.UtcNow;
        var user = User.Create(new UserId(id), UserName.Create("minted-" + id.ToString("N")[..12]), "Minted",
            Enum.Parse<DomainRole>(role, ignoreCase: true), null, now);
        user.Activate(now);
        await users.AddAsync(user, CancellationToken.None);
        return user.SecurityStamp;
    }

    private async Task EnsureSessionAsync(Guid user, Guid session, string? kind, Guid? deviceId)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OidcDbContext>();
        var properties = new Dictionary<string, string> { ["dc_kind"] = kind ?? "" };
        if (deviceId is not null) properties["dc_device"] = deviceId.Value.ToString();
        db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().Add(new OpenIddictEntityFrameworkCoreAuthorization<Guid>
        {
            Id = session,
            Subject = user.ToString(),
            Status = Statuses.Valid,
            Type = AuthorizationTypes.Permanent,
            CreationDate = DateTime.UtcNow,
            Properties = JsonSerializer.Serialize(properties),
        });
        await db.SaveChangesAsync();

        if (kind != "device" || deviceId is null)
            return;
        var devices = scope.ServiceProvider.GetRequiredService<IDeviceRepository>();
        if (await devices.GetAsync(new DeviceId(deviceId.Value), CancellationToken.None) is not null)
            return;
        await devices.AddAsync(Device.Link(new DeviceId(deviceId.Value), new UserId(user), "Minted", DevicePlatform.Linux,
            new SessionId(session), DateTimeOffset.UtcNow), CancellationToken.None);
    }

    /// <summary>A client whose origin is <paramref name="baseAddress"/> (the Host header and the scheme the server sees).</summary>
    public HttpClient ClientAt(string? baseAddress) =>
        baseAddress is null
            ? Client()
            : Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(baseAddress) });

    /// <summary>A browser: HTTPS origin (the cookie is Secure), cookie jar, no automatic redirects.</summary>
    public HttpClient Browser() =>
        Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
            BaseAddress = new Uri("https://localhost"),
        });

    /// <summary>Same origin as <see cref="Browser"/> (the issuer is fixed, not the origin of the request: decision of the user, 2026-11-30).</summary>
    public HttpClient SecureClient() =>
        Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

    public async Task<HttpResponseMessage> GetPrincipalAsync(string? bearer, bool secure = false, string? baseAddress = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/test/principal");
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        return await (baseAddress is not null ? ClientAt(baseAddress) : secure ? SecureClient() : Client()).SendAsync(request);
    }

    public async Task<string> JwksAsync() => await Client().GetStringAsync("/.well-known/jwks");

    /// <summary>
    /// Disposing a Host does not close the idle connections of its Npgsql pool (they live 5 minutes), and every Host leaves 4 to 6 of them: the periodic
    /// services read their last run at start at the same time. Each test has its own database, so they pile up until the container's <c>max_connections</c>
    /// (53300). The pool is cleared here; in production there is one Host and one pool.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        using var connection = new Npgsql.NpgsqlConnection(_connectionString);
        Npgsql.NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>
    /// Drops the database of this Host (for a test that created one only for itself). A database left behind keeps its backends and memory in the container
    /// until it is torn down; call it after <see cref="DisposeAsync"/>.
    /// </summary>
    public async Task DropDatabaseAsync()
    {
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(_connectionString);
        var database = builder.Database;
        builder.Database = "postgres";
        builder.Pooling = false;
        await using var admin = new Npgsql.NpgsqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await using var drop = new Npgsql.NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }
}
