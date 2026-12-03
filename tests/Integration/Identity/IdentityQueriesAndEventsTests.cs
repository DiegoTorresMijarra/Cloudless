using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Setup;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0048: the public queries of Identity and the events that reach handlers of another module after the commit, with PostgreSQL and
/// the real Host (ADR-0017, integration layer). The handlers here play the role of the consumers of Storage.
/// </summary>
public sealed class IdentityQueriesAndEventsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    /// <summary>Records every event it receives, whatever its type, per test host.</summary>
    private sealed class Seen
    {
        public ConcurrentQueue<object> Events { get; } = new();
        public IReadOnlyList<T> Of<T>() => Events.OfType<T>().ToList();
    }

    private sealed class Recorder<T>(Seen seen) : IIdentityEventHandler<T> where T : IIdentityEvent
    {
        public Task HandleAsync(T @event, CancellationToken ct) { seen.Events.Enqueue(@event); return Task.CompletedTask; }
    }

    private sealed class Failing<T> : IIdentityEventHandler<T> where T : IIdentityEvent
    {
        public Task HandleAsync(T @event, CancellationToken ct) => throw new InvalidOperationException("consumer exploded");
    }

    private static void Handlers(IServiceCollection services, Seen seen, bool failingDeviceLinked = false)
    {
        services.AddSingleton(seen);
        if (failingDeviceLinked)
            services.AddSingleton<IIdentityEventHandler<DeviceLinked>, Failing<DeviceLinked>>();
        services.AddSingleton<IIdentityEventHandler<DeviceLinked>>(new Recorder<DeviceLinked>(seen));
        services.AddSingleton<IIdentityEventHandler<UserCreated>>(new Recorder<UserCreated>(seen));
        services.AddSingleton<IIdentityEventHandler<UserDeactivated>>(new Recorder<UserDeactivated>(seen));
        services.AddSingleton<IIdentityEventHandler<DeviceRevoked>>(new Recorder<DeviceRevoked>(seen));
    }

    private async Task<string> NewDatabaseAsync()
    {
        var database = $"idq_{Guid.NewGuid():N}";
        await using var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        return fixture.ConnectionStringFor(database);
    }

    private async Task<OidcTestHost> StartAsync(Seen seen, bool failingDeviceLinked = false, ILoggerProvider? logs = null) =>
        await OidcTestHost.StartAsync(await NewDatabaseAsync(), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, logProvider: logs,
            configureServices: s => Handlers(s, seen, failingDeviceLinked));

    private static async Task<T> WithQueriesAsync<T>(OidcTestHost host, Func<IIdentityQueries, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IIdentityQueries>());
    }

    private static async Task<Guid> LinkDeviceAsync(OidcTestHost host, string userName, string name = "Portátil")
    {
        var bearer = await LoginAsync(host, userName);
        var codeResponse = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, bearer);
        Assert.Equal(HttpStatusCode.Created, codeResponse.StatusCode);
        var code = (await JsonAsync(codeResponse)).GetProperty("code").GetString()!;
        var linked = await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LinkGrant, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api",
            ["link_code"] = code, ["device_name"] = name, ["platform"] = "linux",
        }));
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        return (await JsonAsync(linked)).GetProperty("device_id").GetGuid();
    }

    private static async Task<UserId> SeedAsync(OidcTestHost host, string userName, GlobalRole role, UserId? createdBy = null, bool deactivated = false)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var now = DateTimeOffset.UtcNow;
        var user = User.Create(UserId.New(), UserName.Create(userName), "Persona " + userName, role, createdBy, now);
        user.Activate(now);
        await users.AddAsync(user, UserCredential.CreatePassword(UserCredentialId.New(), user.Id, hasher.Hash(Password), now), CancellationToken.None);
        if (deactivated)
        {
            user.Deactivate(createdBy ?? user.Id, now);
            await users.UpdateAsync(user, CancellationToken.None);
        }
        return user.Id;
    }

    private const string Password = IdentityHttp.Password;

    // Escenario: UserCreated lleva a quien creó al usuario
    // Escenario: UserCreated llega al manejador de otro módulo tras el commit
    [Fact]
    public async Task CreateUser_over_HTTP_delivers_UserCreated_with_the_creator_to_a_handler_of_another_module()
    {
        var seen = new Seen();
        await using var host = await StartAsync(seen);
        var marta = await SeedUserAsync(host, "marta", GlobalRole.Admin);
        var bearer = await LoginAsync(host, "marta");

        var response = await SendAsync(host, HttpMethod.Post, "/api/admin/users", new { userName = "lucia", displayName = "Lucía", role = "user" }, bearer);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var luciaId = (await JsonAsync(response)).GetProperty("user").GetProperty("id").GetGuid();
        Assert.Equal(new UserCreated(luciaId, ContractsRole.User, marta.Value), Assert.Single(seen.Of<UserCreated>()));
        // the handler runs after the commit: the user is already readable
        var summary = await WithQueriesAsync(host, q => q.GetUserSummaryAsync(luciaId, CancellationToken.None));
        Assert.Equal("lucia", summary!.UserName);
    }

    // Escenario: el asistente de primer arranque publica UserCreated
    [Fact]
    public async Task The_setup_wizard_delivers_UserCreated_without_a_creator()
    {
        var seen = new Seen();
        var output = new CapturingCodeOutput();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", NewDatabaseAsync().GetAwaiter().GetResult());
            b.UseTemporaryBlobRoot();
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:PublicUrls:0", "https://nube.example.org");
            b.UseSetting("Identity:Argon2:MemoryKiB", "19456");
            b.UseSetting("Identity:Argon2:Iterations", "2");
            b.ConfigureServices(s => s.AddSingleton<IInstallationCodeOutput>(output));
            b.ConfigureServices(s => Handlers(s, seen));
        });
        _ = factory.Server;

        var response = await factory.CreateClient().PostAsJsonAsync("/api/setup",
            new { installationCode = output.Codes.Last(), userName = "admin", displayName = "Administrador", password = Password });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var userId = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("userId").GetGuid();
        Assert.Equal(new UserCreated(userId, ContractsRole.Superadmin, null), Assert.Single(seen.Of<UserCreated>()));
    }

    // Escenario: nada se publica si CreateUser falla con username_taken
    [Fact]
    public async Task A_CreateUser_that_fails_with_username_taken_delivers_nothing()
    {
        var seen = new Seen();
        await using var host = await StartAsync(seen);
        await SeedUserAsync(host, "marta", GlobalRole.Admin);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var bearer = await LoginAsync(host, "marta");

        var response = await SendAsync(host, HttpMethod.Post, "/api/admin/users", new { userName = "lucia", displayName = "Otra", role = "user" }, bearer);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(seen.Of<UserCreated>());
    }

    // Escenario: un manejador de DeviceLinked que falla no rompe el enlace y el segundo manejador lo recibe
    [Fact]
    public async Task A_failing_DeviceLinked_handler_does_not_break_the_link_and_the_error_is_logged()
    {
        var seen = new Seen();
        var logs = new CapturingLoggerProvider();
        await using var host = await StartAsync(seen, failingDeviceLinked: true, logs: logs);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);

        var deviceId = await LinkDeviceAsync(host, "lucia");

        var linked = Assert.Single(seen.Of<DeviceLinked>());
        Assert.Equal(new DeviceLinked(deviceId, lucia.Value, "linux"), linked);
        Assert.Contains(logs.Messages, m => m.Contains("consumer exploded") && m.Contains("DeviceLinked"));
        Assert.Equal(DeviceStatus.Active, (await WithQueriesAsync(host, q => q.GetDeviceSummaryAsync(deviceId, CancellationToken.None)))!.Status.ToDomain());
    }

    [Fact]
    public async Task Deactivating_a_user_delivers_UserDeactivated_and_DeviceRevoked_to_handlers()
    {
        var seen = new Seen();
        await using var host = await StartAsync(seen);
        var ana = await SeedUserAsync(host, "ana", GlobalRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var deviceId = await LinkDeviceAsync(host, "lucia");
        var bearer = await LoginAsync(host, "ana");

        var response = await SendAsync(host, HttpMethod.Post, $"/api/admin/users/{lucia.Value}/deactivate", null, bearer);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(new UserDeactivated(lucia.Value, ana.Value), Assert.Single(seen.Of<UserDeactivated>()));
        Assert.Equal(new DeviceRevoked(deviceId, lucia.Value), Assert.Single(seen.Of<DeviceRevoked>()));
    }

    // Escenario: las consultas públicas reflejan un usuario desactivado y un Device revocado
    [Fact]
    public async Task Queries_see_a_deactivated_user_as_inactive_and_its_revoked_Device_as_Revoked()
    {
        await using var host = await StartAsync(new Seen());
        await SeedUserAsync(host, "ana", GlobalRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var deviceId = await LinkDeviceAsync(host, "lucia");
        var active = await WithQueriesAsync(host, async q => (await q.IsUserActiveAsync(lucia.Value, CancellationToken.None),
            (await q.GetDeviceSummaryAsync(deviceId, CancellationToken.None))!.Status));
        Assert.Equal((true, IdentityDeviceStatus.Active), active);
        var response = await SendAsync(host, HttpMethod.Post, $"/api/admin/users/{lucia.Value}/deactivate", null, await LoginAsync(host, "ana"));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var (isActive, summary, owner, user, missingOwner, activeDevices) = await WithQueriesAsync(host, async q => (
            await q.IsUserActiveAsync(lucia.Value, CancellationToken.None),
            await q.GetDeviceSummaryAsync(deviceId, CancellationToken.None),
            await q.GetDeviceOwnerAsync(deviceId, CancellationToken.None),
            await q.GetUserSummaryAsync(lucia.Value, CancellationToken.None),
            await q.GetDeviceOwnerAsync(Guid.NewGuid(), CancellationToken.None),
            await q.ListActiveDevicesAsync(0, 100, CancellationToken.None)));

        Assert.False(isActive);
        Assert.Equal(IdentityDeviceStatus.Revoked, summary!.Status);
        Assert.Equal(lucia.Value, summary.UserId);
        Assert.Equal(lucia.Value, owner); // the owner of a revoked Device is still known
        Assert.Equal(IdentityUserStatus.Deactivated, user!.Status);
        Assert.Null(missingOwner);
        Assert.Empty(activeDevices);
    }

    // Escenario: listar usuarios por rol y por creador
    [Fact]
    public async Task ListUsers_filters_by_role_creator_and_status_and_the_filters_combine()
    {
        await using var host = await StartAsync(new Seen());
        var ana = await SeedAsync(host, "ana", GlobalRole.Superadmin);
        var luis = await SeedAsync(host, "luis", GlobalRole.Admin, createdBy: ana);
        var eva = await SeedAsync(host, "eva", GlobalRole.User, createdBy: luis, deactivated: true);

        var (superadmins, byLuis, byLuisActive, byLuisDeactivated, all) = await WithQueriesAsync(host, async q => (
            await q.ListUsersAsync(new IdentityUserFilter(IdentityUserStatus.Active, ContractsRole.Superadmin), CancellationToken.None),
            await q.ListUsersAsync(new IdentityUserFilter(CreatedByUserId: luis.Value), CancellationToken.None),
            await q.ListUsersAsync(new IdentityUserFilter(IdentityUserStatus.Active, CreatedByUserId: luis.Value), CancellationToken.None),
            await q.ListUsersAsync(new IdentityUserFilter(IdentityUserStatus.Deactivated, CreatedByUserId: luis.Value), CancellationToken.None),
            await q.ListUsersAsync(new IdentityUserFilter(), CancellationToken.None)));

        Assert.Equal(["ana"], superadmins.Select(u => u.UserName));
        Assert.Equal([eva.Value], byLuis.Select(u => u.Id));
        Assert.Equal(luis.Value, byLuis.Single().CreatedByUserId);
        Assert.Empty(byLuisActive);
        Assert.Equal(["eva"], byLuisDeactivated.Select(u => u.UserName));
        Assert.Equal(["ana", "eva", "luis"], all.Select(u => u.UserName));
        Assert.Equal(ContractsRole.Admin, all.Single(u => u.UserName == "luis").Role);
    }

    [Fact]
    public async Task ListUsers_paginates_by_user_name()
    {
        await using var host = await StartAsync(new Seen());
        foreach (var name in new[] { "ana", "beto", "carla" })
            await SeedAsync(host, name, GlobalRole.User);

        var page = await WithQueriesAsync(host, q => q.ListUsersAsync(new IdentityUserFilter(Skip: 1, Take: 1), CancellationToken.None));

        Assert.Equal(["beto"], page.Select(u => u.UserName));
    }
}

internal static class IdentityStatusExtensions
{
    public static DeviceStatus ToDomain(this IdentityDeviceStatus status) => (DeviceStatus)(int)status;
}
