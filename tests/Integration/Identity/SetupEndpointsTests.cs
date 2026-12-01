using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using DeviceCloud.Identity.Infrastructure.Setup;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Records every code the Host "prints" (a replacement of the console sink, so tests do not race on Console.Out).</summary>
internal sealed class CapturingCodeOutput : IInstallationCodeOutput
{
    public ConcurrentQueue<string> Codes { get; } = new();
    public void Write(string code) => Codes.Enqueue(code);
}

/// <summary>Logger provider that keeps every formatted message and its exception text.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();
    public ILogger CreateLogger(string categoryName) => new Capture(Messages);
    public void Dispose() { }

    private sealed class Capture(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            messages.Enqueue(formatter(state, exception) + exception);
    }
}

/// <summary>Issue 0021: first-start wizard endpoints against PostgreSQL (ADR-0017, integration layer).</summary>
public sealed class SetupEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Password = "caballo grapa batería";

    private sealed record Host(WebApplicationFactory<Program> Factory, CapturingCodeOutput Output, CapturingLoggerProvider Logs, string ConnectionString)
        : IAsyncDisposable
    {
        public string Code => Output.Codes.Last();
        public ValueTask DisposeAsync() => Factory.DisposeAsync();
    }

    private async Task<string> NewDatabaseAsync()
    {
        var database = $"setup_{Guid.NewGuid():N}";
        await using var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        return fixture.ConnectionStringFor(database);
    }

    private static Host StartHost(string connectionString, int rateLimit = 100)
    {
        var output = new CapturingCodeOutput();
        var logs = new CapturingLoggerProvider();
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", connectionString);
            b.UseTemporaryBlobRoot();
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:PublicUrls:0", "https://nube.example.org");
            b.UseSetting("Identity:RateLimitPerMinute", rateLimit.ToString());
            b.UseSetting("Identity:Argon2:MemoryKiB", "19456");
            b.UseSetting("Identity:Argon2:Iterations", "2");
            b.ConfigureServices(s => s.AddSingleton<IInstallationCodeOutput>(output));
            b.ConfigureServices(s => s.AddLogging(l => l.AddProvider(logs)));
        });
        _ = factory.Server; // starts the Host: migrations and code issuance happen here
        return new Host(factory, output, logs, connectionString);
    }

    private static Task<HttpResponseMessage> Setup(HttpClient client, string code, string userName = "admin", string password = Password) =>
        client.PostAsJsonAsync("/api/setup", new { installationCode = code, userName, displayName = "Administrador", password });

    private static async Task<bool> SetupRequired(HttpClient client)
    {
        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/setup/status"));
        return doc.RootElement.GetProperty("setupRequired").GetBoolean();
    }

    private static async Task<string> ErrorCode(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("code").GetString()!;
    }

    private static async Task<List<(string Action, string Details)>> AuditActions(Host host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        return (await audit.Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync())
            .Select(e => (e.Action, e.DetailsJson)).ToList();
    }

    // Escenario: crear el superadmin
    [Fact]
    public async Task Setup_with_the_printed_code_creates_the_active_superadmin()
    {
        await using var host = StartHost(await NewDatabaseAsync());
        var client = host.Factory.CreateClient();
        Assert.True(await SetupRequired(client));

        var response = await Setup(client, host.Code);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var userId = body.RootElement.GetProperty("userId").GetGuid();
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var user = await db.Users.AsNoTracking().SingleAsync();
            Assert.Equal(userId, user.Id.Value);
            Assert.Equal(GlobalRole.Superadmin, user.Role);
            Assert.Equal(UserStatus.Active, user.Status);
            Assert.Single(await db.UserCredentials.AsNoTracking().ToListAsync());
        }
        Assert.False(await SetupRequired(client));
        var actions = (await AuditActions(host)).Select(a => a.Action).ToList();
        Assert.Contains("identity.setup.completed", actions);
        Assert.Contains("identity.user.created", actions);
    }

    // Escenario: código de instalación incorrecto
    [Fact]
    public async Task A_wrong_code_answers_403_is_audited_and_the_printed_code_still_works()
    {
        await using var host = StartHost(await NewDatabaseAsync());
        var client = host.Factory.CreateClient();

        var denied = await Setup(client, "ZZZZ-ZZZZ-ZZZZ");

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("installation_code_invalid", await ErrorCode(denied));
        var audit = await AuditActions(host);
        var entry = Assert.Single(audit, a => a.Action == "identity.access.denied");
        Assert.DoesNotContain("ZZZZ", entry.Details);
        Assert.DoesNotContain(host.Code, entry.Details);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            Assert.Empty(await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.ToListAsync());

        Assert.Equal(HttpStatusCode.Created, (await Setup(client, host.Code)).StatusCode);
    }

    // Escenario: el código no sobrevive a un reinicio ni a la instalación
    [Fact]
    public async Task The_code_does_not_survive_a_restart_and_nothing_is_printed_after_the_setup()
    {
        var connectionString = await NewDatabaseAsync();
        string first;
        await using (var host = StartHost(connectionString))
        {
            first = host.Code;
            Assert.Single(host.Output.Codes);
        }

        await using (var restarted = StartHost(connectionString))
        {
            Assert.Single(restarted.Output.Codes);
            Assert.NotEqual(first, restarted.Code);
            var client = restarted.Factory.CreateClient();
            var old = await Setup(client, first);
            Assert.Equal(HttpStatusCode.Forbidden, old.StatusCode);
            Assert.Equal("installation_code_invalid", await ErrorCode(old));
            Assert.Equal(HttpStatusCode.Created, (await Setup(client, restarted.Code)).StatusCode);
        }

        await using var afterSetup = StartHost(connectionString);
        Assert.Empty(afterSetup.Output.Codes);
    }

    // Escenario: el código no sobrevive ... (salida estándar real)
    [Collection("ObservabilityEnvironment")] // Console.SetOut is process-wide: serial collection
    public sealed class StandardOutput(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
    {
        [Fact]
        public async Task The_code_is_written_to_standard_output_and_never_to_ILogger()
        {
            var database = $"setup_{Guid.NewGuid():N}";
            await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
            {
                await admin.OpenAsync();
                await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
                await create.ExecuteNonQueryAsync();
            }

            var original = Console.Out;
            var captured = new StringWriter();
            var logs = new CapturingLoggerProvider();
            Console.SetOut(captured);
            try
            {
                await using (var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
                {
                    b.UseSetting("ConnectionStrings:DeviceCloud", fixture.ConnectionStringFor(database));
                    b.UseTemporaryBlobRoot();
                    b.UseDataProtectionCertificate();
                    b.UseSetting("Identity:PublicUrls:0", "https://nube.example.org");
                    b.ConfigureServices(s => s.AddLogging(l => l.AddProvider(logs)));
                }))
                {
                    _ = factory.Server;
                } // disposing drains the console logger queue
            }
            finally
            {
                Console.SetOut(original);
            }

            var match = System.Text.RegularExpressions.Regex.Match(captured.ToString(), "[0-9A-Z]{4}-[0-9A-Z]{4}-[0-9A-Z]{4}");
            Assert.True(match.Success, "the installation code was not written to standard output");
            Assert.NotEmpty(logs.Messages);
            Assert.DoesNotContain(logs.Messages, m => m.Contains(match.Value) || m.Contains(match.Value.Replace("-", "")));
        }
    }

    // Escenario: el código no llega a los logs exportados
    [Fact]
    public async Task No_ILogger_record_contains_the_code()
    {
        await using var host = StartHost(await NewDatabaseAsync());
        var client = host.Factory.CreateClient();
        await Setup(client, "ZZZZ-ZZZZ-ZZZZ");
        await Setup(client, host.Code);

        Assert.NotEmpty(host.Logs.Messages);
        Assert.DoesNotContain(host.Logs.Messages, m => m.Contains(host.Code) || m.Contains(host.Code.Replace("-", "")));
    }

    // Escenario: el asistente queda desactivado
    [Fact]
    public async Task After_the_setup_a_new_request_answers_409_and_creates_nothing_nor_audits_a_denial()
    {
        await using var host = StartHost(await NewDatabaseAsync());
        var client = host.Factory.CreateClient();
        var code = host.Code;
        Assert.Equal(HttpStatusCode.Created, (await Setup(client, code)).StatusCode);

        var again = await Setup(client, code, userName: "other");

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("setup_already_completed", await ErrorCode(again));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        Assert.Single(await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.ToListAsync());
        Assert.DoesNotContain(await AuditActions(host), a => a.Action == "identity.access.denied");
    }

    // Escenario: dos asistentes a la vez
    [Fact]
    public async Task Two_simultaneous_setups_yield_one_201_one_409_and_one_superadmin()
    {
        await using var host = StartHost(await NewDatabaseAsync());
        var client = host.Factory.CreateClient();
        var code = host.Code;

        var responses = await Task.WhenAll(Setup(client, code, "admin"), Setup(client, code, "admin2"));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).OrderBy(s => (int)s));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.AsNoTracking().ToListAsync();
        Assert.Single(users);
        Assert.Equal(GlobalRole.Superadmin, users[0].Role);
    }

    // Escenario: contraseña que no cumple la política
    [Fact]
    public async Task A_weak_password_answers_400_with_the_reasons_and_setup_stays_required()
    {
        await using var host = StartHost(await NewDatabaseAsync());
        var client = host.Factory.CreateClient();

        var response = await Setup(client, host.Code, password: "password");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("password_policy_violation", body.RootElement.GetProperty("code").GetString());
        var reasons = body.RootElement.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).ToList();
        Assert.Contains("too_short", reasons);
        Assert.Contains("common_password", reasons);
        Assert.True(await SetupRequired(client));
        Assert.Equal(HttpStatusCode.Created, (await Setup(client, host.Code)).StatusCode); // the code was not consumed
    }

    [Fact]
    public async Task An_invalid_user_name_answers_400()
    {
        await using var host = StartHost(await NewDatabaseAsync());

        var response = await Setup(host.Factory.CreateClient(), host.Code, userName: "a b");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_username", await ErrorCode(response));
    }

    // Escenario: sin credenciales por defecto
    [Fact]
    public async Task A_fresh_deployment_has_no_users_or_credentials_and_requires_the_setup()
    {
        await using var host = StartHost(await NewDatabaseAsync());

        Assert.True(await SetupRequired(host.Factory.CreateClient()));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(0, await db.Users.CountAsync());
        Assert.Equal(0, await db.UserCredentials.CountAsync());
        Assert.Equal(0, await db.Installation.CountAsync());
    }

    // Escenario: abuso del endpoint
    [Fact]
    public async Task Requests_over_the_limit_from_one_address_answer_429_with_problem_details()
    {
        await using var host = StartHost(await NewDatabaseAsync(), rateLimit: 3);
        var client = host.Factory.CreateClient();

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await Setup(client, "ZZZZ-ZZZZ-ZZZZ")).StatusCode);
        var limited = await Setup(client, host.Code);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("application/problem+json", limited.Content.Headers.ContentType?.MediaType);
        Assert.True(await SetupRequired(client)); // nothing was created by the rejected request
    }
}
