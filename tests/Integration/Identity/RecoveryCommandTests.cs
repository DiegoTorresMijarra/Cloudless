using System.Diagnostics;
using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Host.CommandLine;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0040: <c>identity recover</c>, the command-line mode of the Host, against PostgreSQL (ADR-0017, integration layer). The
/// command runs in process through <see cref="HostCommandLine.RunAsync"/>; the product Host (OidcTestHost) only migrates, seeds
/// and proves the link over HTTP. One test starts the real <c>DeviceCloud.Host.dll</c> as a process.
/// </summary>
public sealed class RecoveryCommandTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string NewPassword = "tren azul montaña 42";
    private static readonly string[] PublicUrls = ["https://nas.lan", "https://nube.ejemplo.org"];

    internal sealed class CapturingOutput : IHostCommandOutput
    {
        public List<string> Results { get; } = [];
        public List<string> Errors { get; } = [];
        public void WriteResult(string text) => Results.Add(text);
        public void WriteError(string text) => Errors.Add(text);
    }

    internal sealed record Run(int ExitCode, CapturingOutput Output, CapturingLoggerProvider Logs)
    {
        public string Link => Assert.Single(Output.Results, r => r.Contains("/invitation#")).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Single(w => w.Contains("/invitation#"));

        public string Token => Link[(Link.IndexOf('#') + 1)..];
    }

    internal static async Task<string> NewDatabaseAsync(IdentityDatabaseFixture fixture)
    {
        var database = $"recovery_{Guid.NewGuid():N}";
        await using var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        return fixture.ConnectionStringFor(database);
    }

    internal static Task<OidcTestHost> StartHostAsync(string connectionString) =>
        OidcTestHost.StartAsync(connectionString, harness: false, publicUrls: PublicUrls,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });

    /// <summary>The configuration an operator gives the container, applied to the command-line builder.</summary>
    internal static void Configure(IHostApplicationBuilder builder, string connectionString, ILoggerProvider? logs = null)
    {
        builder.Configuration["ConnectionStrings:DeviceCloud"] = connectionString;
        for (var i = 0; i < PublicUrls.Length; i++)
            builder.Configuration[$"Identity:PublicUrls:{i}"] = PublicUrls[i];
        builder.Configuration["Identity:Argon2:MemoryKiB"] = "19456";
        builder.Configuration["Identity:Argon2:Iterations"] = "2";
        if (logs is not null)
            builder.Logging.AddProvider(logs);
    }

    private static async Task<Run> RecoverAsync(string connectionString, params string[] options)
    {
        var output = new CapturingOutput();
        var logs = new CapturingLoggerProvider();
        var exit = await HostCommandLine.RunAsync(["identity", "recover", .. options], output, b => Configure(b, connectionString, logs));
        return new Run(exit, output, logs);
    }

    internal static async Task<UserId> SeedSuperadminAsync(OidcTestHost host, string userName, bool deactivated = false)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var now = DateTimeOffset.UtcNow;
        var user = User.CreateSuperadmin(UserId.New(), UserName.Create(userName), "Propietario " + userName, now);
        await users.AddAsync(user, UserCredential.CreatePassword(UserCredentialId.New(), user.Id, hasher.Hash(Password), now), CancellationToken.None);
        if (deactivated)
        {
            user.Deactivate(user.Id, now);
            await users.UpdateAsync(user, CancellationToken.None);
        }

        return user.Id;
    }

    /// <summary>Locks the user out for real: five failed logins over HTTP.</summary>
    internal static async Task LockOutAsync(OidcTestHost host, string userName)
    {
        using var browser = host.Browser();
        for (var i = 0; i < User.LockoutThreshold; i++)
            await LoginAttemptAsync(browser, userName, "contraseña equivocada");
        Assert.NotEqual(HttpStatusCode.NoContent, await LoginStatusAsync(host, userName, Password));
    }

    private static async Task<HttpStatusCode> LoginStatusAsync(OidcTestHost host, string userName, string password)
    {
        using var browser = host.Browser();
        return (await LoginAttemptAsync(browser, userName, password)).StatusCode;
    }

    private static async Task<User> LoadAsync(OidcTestHost host, UserId id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetAsync(id, CancellationToken.None))!;
    }

    private static async Task<int> InvitationCountAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Invitations.CountAsync();
    }

    private sealed record AuditRow(string Action, string PrincipalType, string Outcome, string? TargetId, string DetailsJson);

    private static async Task<List<AuditRow>> RecoveryAuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "identity.recovery.used").ToListAsync();
        return entries.Select(e =>
        {
            var json = JsonDocument.Parse(e.DetailsJson).RootElement;
            return new AuditRow(e.Action, e.PrincipalType, json.GetProperty("outcome").GetString()!,
                json.TryGetProperty("targetId", out var t) ? t.GetString() : null, e.DetailsJson);
        }).ToList();
    }

    // Escenario: recuperar al superadmin bloqueado
    [Fact]
    public async Task Recovering_the_locked_superadmin_prints_the_link_unlocks_and_audits()
    {
        var connectionString = await NewDatabaseAsync(fixture);
        await using var host = await StartHostAsync(connectionString);
        var admin = await SeedSuperadminAsync(host, "admin");
        await LockOutAsync(host, "admin");
        Assert.True((await LoadAsync(host, admin)).IsLockedOut(DateTimeOffset.UtcNow));

        var run = await RecoverAsync(connectionString, "--user", "admin");

        Assert.Equal(HostCommandLine.Success, run.ExitCode);
        Assert.Empty(run.Output.Errors);
        Assert.StartsWith("https://nas.lan/invitation#", run.Link);
        var reloaded = await LoadAsync(host, admin);
        Assert.False(reloaded.IsLockedOut(DateTimeOffset.UtcNow));
        Assert.Equal(0, reloaded.FailedLoginCount);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var invitation = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Invitations.AsNoTracking().SingleAsync();
            Assert.Equal(InvitationPurpose.PasswordReset, invitation.Purpose);
            Assert.True(Equals(invitation.CreatedByUserId, null), "CreatedByUserId must be null"); // a recovery has no issuer (identity.md: IssuedByUserId null)
        }

        var audit = Assert.Single(await RecoveryAuditAsync(host));
        Assert.Equal("system", audit.PrincipalType, ignoreCase: true);
        Assert.Equal("succeeded", audit.Outcome, ignoreCase: true);
        Assert.Equal(admin.Value.ToString(), audit.TargetId);
        Assert.DoesNotContain(run.Token, audit.DetailsJson);
        // Escenario: el enlace no queda en los logs
        Assert.DoesNotContain(run.Logs.Messages, m => m.Contains(run.Token) || m.Contains(run.Link));
    }

    // Escenario: la recuperación usa la operación común de desbloqueo
    [Fact]
    public async Task The_link_resets_the_password_and_the_superadmin_can_log_in_again()
    {
        var connectionString = await NewDatabaseAsync(fixture);
        await using var host = await StartHostAsync(connectionString);
        var admin = await SeedSuperadminAsync(host, "admin");
        await LockOutAsync(host, "admin");
        var stamp = (await LoadAsync(host, admin)).SecurityStamp;

        var run = await RecoverAsync(connectionString, "--user", "admin");
        var accepted = await SendAsync(host, HttpMethod.Post, "/api/invitations/accept", new { token = run.Token, password = NewPassword }, null);

        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        Assert.NotEqual(stamp, (await LoadAsync(host, admin)).SecurityStamp);
        Assert.Equal(HttpStatusCode.NoContent, await LoginStatusAsync(host, "admin", NewPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(host, "admin", Password));
    }

    // Escenario: el comando rechaza a quien no es superadmin
    [Fact]
    public async Task A_user_that_is_not_superadmin_is_refused_and_nothing_changes()
    {
        var connectionString = await NewDatabaseAsync(fixture);
        await using var host = await StartHostAsync(connectionString);
        await SeedSuperadminAsync(host, "admin");
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        await LockOutAsync(host, "lucia");

        var run = await RecoverAsync(connectionString, "--user", "lucia");

        Assert.NotEqual(HostCommandLine.Success, run.ExitCode);
        Assert.Empty(run.Output.Results);
        Assert.Contains(run.Output.Errors, e => e.Contains("solo para superadmin"));
        Assert.True((await LoadAsync(host, lucia)).IsLockedOut(DateTimeOffset.UtcNow));
        Assert.Equal(0, await InvitationCountAsync(host));
        Assert.Empty(await RecoveryAuditAsync(host));
    }

    // Escenario: usuario inexistente o desactivado
    [Theory]
    [InlineData("nadie", "user_not_found")]
    [InlineData("raiz", "user_not_active")]
    public async Task An_unknown_or_deactivated_user_is_refused_and_nothing_changes(string userName, string code)
    {
        var connectionString = await NewDatabaseAsync(fixture);
        await using var host = await StartHostAsync(connectionString);
        await SeedSuperadminAsync(host, "raiz", deactivated: true);

        var run = await RecoverAsync(connectionString, "--user", userName);

        Assert.NotEqual(HostCommandLine.Success, run.ExitCode);
        Assert.Empty(run.Output.Results);
        Assert.Contains(run.Output.Errors, e => e.Contains(code));
        Assert.Equal(0, await InvitationCountAsync(host));
        Assert.Empty(await RecoveryAuditAsync(host));
    }

    // Escenario: el enlace usa una URL pública configurada
    [Fact]
    public async Task The_link_uses_a_configured_public_url_and_refuses_any_other()
    {
        var connectionString = await NewDatabaseAsync(fixture);
        await using var host = await StartHostAsync(connectionString);
        await SeedSuperadminAsync(host, "admin");

        var other = await RecoverAsync(connectionString, "--user", "admin", "--public-url", "https://otra.ejemplo.org");
        Assert.NotEqual(HostCommandLine.Success, other.ExitCode);
        Assert.Empty(other.Output.Results);
        Assert.Contains(other.Output.Errors, e => e.Contains("public_url_not_configured"));
        Assert.Equal(0, await InvitationCountAsync(host));

        var second = await RecoverAsync(connectionString, "--user", "admin", "--public-url", "https://nube.ejemplo.org");
        Assert.Equal(HostCommandLine.Success, second.ExitCode);
        Assert.StartsWith("https://nube.ejemplo.org/invitation#", second.Link);

        var canonical = await RecoverAsync(connectionString, "--user", "admin");
        Assert.Equal(HostCommandLine.Success, canonical.ExitCode);
        Assert.StartsWith("https://nas.lan/invitation#", canonical.Link);
    }

    // Escenario: ningún endpoint de la API ejecuta la recuperación
    [Fact]
    public async Task No_endpoint_of_the_Host_runs_the_recovery()
    {
        var connectionString = await NewDatabaseAsync(fixture);
        await using var host = await StartHostAsync(connectionString);

        var routes = host.Factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();

        Assert.NotEmpty(routes);
        Assert.Contains("/api/invitations/accept", routes);
        Assert.DoesNotContain(routes, r => r.Contains("recover", StringComparison.OrdinalIgnoreCase));
    }

    // Escenarios: recuperar al superadmin bloqueado y el enlace no queda en los logs, con el proceso real del contenedor
    [Fact]
    public async Task The_real_process_prints_only_the_link_on_standard_output_and_logs_without_it_on_standard_error()
    {
        var connectionString = await NewDatabaseAsync(fixture);
        await using var host = await StartHostAsync(connectionString);
        await SeedSuperadminAsync(host, "admin");

        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var arg in new[] { Path.Combine(AppContext.BaseDirectory, "DeviceCloud.Host.dll"), "identity", "recover", "--user", "admin" })
            info.ArgumentList.Add(arg);
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        info.Environment["ConnectionStrings__DeviceCloud"] = connectionString;
        info.Environment["Storage__BlobStore__FileSystem__RootPath"] = TemporaryBlobRoot.NewPath();
        info.Environment["Identity__PublicUrls__0"] = PublicUrls[0];
        info.Environment["Identity__PublicUrls__1"] = PublicUrls[1];
        // No DataProtection__CertificatePath: the command does not need the installation certificate.
        info.Environment.Remove("DataProtection__CertificatePath");

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        var output = await stdout;
        var errors = await stderr;

        Assert.True(process.ExitCode == HostCommandLine.Success, $"exit {process.ExitCode}\nstdout:\n{output}\nstderr:\n{errors}");
        var link = System.Text.RegularExpressions.Regex.Match(output, @"https://nas\.lan/invitation#\S+").Value;
        Assert.NotEmpty(link);
        Assert.DoesNotContain(output.Split('\n'), line => line.TrimStart().StartsWith('{')); // no log line on standard output
        Assert.DoesNotContain(link[(link.IndexOf('#') + 1)..], errors);
    }
}

/// <summary>Issue 0040: the default output of the command is the real standard output, never <c>ILogger</c>.</summary>
[Collection("ObservabilityEnvironment")] // Console.SetOut is process-wide: serial collection
public sealed class RecoveryCommandStandardOutputTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    // Escenario: el enlace no queda en los logs
    [Fact]
    public async Task The_link_is_written_to_standard_output_and_the_logs_go_to_standard_error_without_it()
    {
        var connectionString = await RecoveryCommandTests.NewDatabaseAsync(fixture);
        await using var host = await RecoveryCommandTests.StartHostAsync(connectionString);
        await RecoveryCommandTests.SeedSuperadminAsync(host, "admin");

        var originalOut = Console.Out;
        var originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var logs = new CapturingLoggerProvider();
        int exit;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            exit = await HostCommandLine.RunAsync(["identity", "recover", "--user", "admin"],
                configure: b => RecoveryCommandTests.Configure(b, connectionString, logs));
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        Assert.Equal(HostCommandLine.Success, exit);
        var link = System.Text.RegularExpressions.Regex.Match(stdout.ToString(), @"https://nas\.lan/invitation#\S+").Value;
        Assert.NotEmpty(link);
        var token = link[(link.IndexOf('#') + 1)..];
        Assert.NotEmpty(logs.Messages);
        Assert.DoesNotContain(logs.Messages, m => m.Contains(token));
        Assert.DoesNotContain(token, stderr.ToString());
    }
}
