using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0448 / ADR-0046 point 5: before any hosted service and before anything uses Data Protection, the Host checks the whole
/// ring against the mounted certificates and refuses to start (non-zero exit code, ring untouched) instead of regenerating keys.
/// Failures run the real Host as a process; the successful paths use the in-process host.
/// </summary>
public sealed class KeyRingStartupTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly string HostDll = Path.Combine(AppContext.BaseDirectory, "DeviceCloud.Host.dll");

    private async Task<string> NewDatabaseAsync()
    {
        var database = $"keyring_{Guid.NewGuid():N}";
        await using var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        return fixture.ConnectionStringFor(database);
    }

    /// <summary>A database whose ring (and OpenIddict keys) were created by a Host with <paramref name="certificate"/>.</summary>
    private async Task<string> RingEncryptedWithAsync(string certificate)
    {
        var connectionString = await NewDatabaseAsync();
        await using (await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: certificate)) { }
        return connectionString;
    }

    private sealed record Snapshot(IReadOnlyList<string> Ring, IReadOnlyList<string> ServerKeys);

    private static async Task<Snapshot> SnapshotAsync(string connectionString)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return new Snapshot(
            await ReadAsync(connection, "SELECT \"Id\"::text || '|' || coalesce(\"FriendlyName\", '') || '|' || \"Xml\" FROM identity.data_protection_keys ORDER BY \"Id\""),
            await ReadAsync(connection, "SELECT \"Id\"::text || '|' || \"ProtectedPrivateKey\" FROM identity.oidc_keys ORDER BY \"Id\""));
    }

    private static async Task<List<string>> ReadAsync(Npgsql.NpgsqlConnection connection, string sql)
    {
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        return rows;
    }

    private static async Task<List<string>> RingXmlAsync(string connectionString)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return await ReadAsync(connection, "SELECT \"Xml\" FROM identity.data_protection_keys ORDER BY \"Id\"");
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed record Outcome(int ExitCode, string Output);

    private static Task<Outcome> RunHostToExitAsync(string connectionString, string certificatePath, params string[] previous) =>
        RunHostToExitAsync(connectionString, certificatePath, new Dictionary<string, string>(), previous);

    private static async Task<Outcome> RunHostToExitAsync(string connectionString, string certificatePath,
        IReadOnlyDictionary<string, string> environment, params string[] previous)
    {
        var info = new ProcessStartInfo("dotnet", $"\"{HostDll}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        info.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{FreePort()}";
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        info.Environment["ConnectionStrings__DeviceCloud"] = connectionString;
        info.Environment["Storage__BlobStore__FileSystem__RootPath"] = TemporaryBlobRoot.NewPath();
        info.Environment["Identity__PublicUrls__0"] = "https://nube.example.org";
        info.Environment["Identity__Argon2__MemoryKiB"] = "19456";
        info.Environment["Identity__Argon2__Iterations"] = "2";
        info.Environment["DataProtection__CertificatePath"] = certificatePath;
        for (var i = 0; i < previous.Length; i++)
            info.Environment[$"DataProtection__PreviousCertificatePaths__{i}"] = previous[i];

        foreach (var (key, value) in environment)
            info.Environment[key] = value;

        using var process = Process.Start(info)!;
        var output = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Assert.Fail("The Host did not exit: it should have refused to start. Output: " + string.Concat(await output));
        }
        return new Outcome(process.ExitCode, string.Concat(await output));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    // Escenario: certificado equivocado
    [Fact]
    public async Task A_ring_encrypted_with_A_and_B_mounted_stops_the_host_with_both_thumbprints_and_the_ring_unchanged()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var b = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await RingEncryptedWithAsync(a);
        var before = await SnapshotAsync(connectionString);

        var outcome = await RunHostToExitAsync(connectionString, b);

        Assert.Equal(1, outcome.ExitCode);
        Assert.Contains("Device Cloud cannot start: key_ring_certificate_mismatch", outcome.Output);
        Assert.Contains(TestCertificates.Thumbprint(a), outcome.Output);
        Assert.Contains(TestCertificates.Thumbprint(b), outcome.Output);
        Assert.Contains("deploy/README.md", outcome.Output);
        Assert.Equal(before.Ring, (await SnapshotAsync(connectionString)).Ring);
    }

    // Revisión final de E1 (hallazgo 4): también sin migraciones automáticas el Host comprueba el anillo antes de usarlo.
    [Fact]
    public async Task With_automatic_migrations_disabled_a_ring_encrypted_with_A_and_B_mounted_still_stops_the_host()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var b = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await RingEncryptedWithAsync(a);
        var before = await SnapshotAsync(connectionString);

        var outcome = await RunHostToExitAsync(connectionString, b, new Dictionary<string, string>
        {
            ["Identity__ApplyMigrationsOnStartup"] = "false",
            ["Audit__ApplyMigrationsOnStartup"] = "false",
        });

        Assert.Equal(1, outcome.ExitCode);
        Assert.Contains("Device Cloud cannot start: key_ring_certificate_mismatch", outcome.Output);
        Assert.Equal(before.Ring, (await SnapshotAsync(connectionString)).Ring);
    }

    // Escenario: arranque sin base de datos. Revisión final de E1 (hallazgo 4): la comprobación del anillo falla en cerrado,
    // también sin migraciones automáticas.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unreachable_database_stops_the_host_with_key_ring_unreachable(bool applyMigrations)
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        const string unreachable = "Host=127.0.0.1;Port=1;Database=devicecloud;Username=x;Password=secret-value;Timeout=3;Command Timeout=3";

        var outcome = await RunHostToExitAsync(unreachable, a, new Dictionary<string, string>
        {
            ["Identity__ApplyMigrationsOnStartup"] = applyMigrations.ToString(),
            ["Audit__ApplyMigrationsOnStartup"] = applyMigrations.ToString(),
        });

        Assert.Equal(1, outcome.ExitCode);
        Assert.Contains("Device Cloud cannot start: key_ring_unreachable: cannot connect to PostgreSQL at 127.0.0.1:1 (database 'devicecloud')", outcome.Output);
        Assert.DoesNotContain("secret-value", outcome.Output); // never echo the password
    }

    // Escenario: nunca regenerar en silencio
    [Fact]
    public async Task After_a_certificate_mismatch_no_ring_key_was_created_and_the_OpenIddict_keys_were_not_regenerated()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var b = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await RingEncryptedWithAsync(a);
        var before = await SnapshotAsync(connectionString);
        Assert.NotEmpty(before.ServerKeys);

        var outcome = await RunHostToExitAsync(connectionString, b);

        Assert.NotEqual(0, outcome.ExitCode);
        var after = await SnapshotAsync(connectionString);
        Assert.Equal(before.Ring, after.Ring);
        Assert.Equal(before.ServerKeys, after.ServerKeys);
        // And the right certificate still opens everything.
        await using var again = await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: a);
        Assert.Contains("\"keys\"", await again.JwksAsync());
    }

    [Fact]
    public async Task A_key_whose_encrypted_secret_does_not_decrypt_with_the_mounted_certificate_stops_the_host()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await RingEncryptedWithAsync(a);
        // Same certificate in the key info, damaged ciphertext of the wrapped key: only decrypting the descriptor detects it.
        await ExecuteAsync(connectionString,
            "UPDATE identity.data_protection_keys SET \"Xml\" = regexp_replace(\"Xml\", '<CipherValue>[^<]{8}', '<CipherValue>AAAAAAAA')");
        var before = await SnapshotAsync(connectionString);

        var outcome = await RunHostToExitAsync(connectionString, a);

        Assert.Equal(1, outcome.ExitCode);
        Assert.Contains("key_ring_certificate_mismatch", outcome.Output);
        Assert.Contains("cannot be decrypted", outcome.Output);
        Assert.Equal(before, await SnapshotAsync(connectionString), SnapshotComparer.Instance);
    }

    // Escenario: clave en claro en el anillo
    [Fact]
    public async Task A_key_stored_without_encryption_stops_the_host_with_key_ring_unencrypted_key()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await RingEncryptedWithAsync(a);
        InsertUnencryptedKey(connectionString);
        var before = await SnapshotAsync(connectionString);

        var outcome = await RunHostToExitAsync(connectionString, a);

        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains("key_ring_unencrypted_key", outcome.Output);
        Assert.Equal(before, await SnapshotAsync(connectionString), SnapshotComparer.Instance);
    }

    /// <summary>A key written by Data Protection without any XML encryptor: what a misconfigured server would leave behind.</summary>
    private static void InsertUnencryptedKey(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<OidcDbContext>(o => o
            .UseNpgsql(connectionString, n => n.MigrationsHistoryTable(OidcDbContext.MigrationsHistoryTable, OidcDbContext.Schema))
            .UseOpenIddict<Guid>());
        services.AddDataProtection().SetApplicationName("DeviceCloud").PersistKeysToDbContext<OidcDbContext>();
        using var provider = services.BuildServiceProvider();
        var now = DateTimeOffset.UtcNow;
        provider.GetRequiredService<IKeyManager>().CreateNewKey(now, now.AddDays(90));
    }

    // Escenario: anillo vacío en una instalación existente
    [Fact]
    public async Task An_emptied_ring_with_OpenIddict_keys_stored_stops_the_host_with_key_ring_missing()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await RingEncryptedWithAsync(a);
        await ExecuteAsync(connectionString, "DELETE FROM identity.data_protection_keys");
        var before = await SnapshotAsync(connectionString);
        Assert.NotEmpty(before.ServerKeys);

        var outcome = await RunHostToExitAsync(connectionString, a);

        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains("key_ring_missing", outcome.Output);
        var after = await SnapshotAsync(connectionString);
        Assert.Empty(after.Ring);
        Assert.Equal(before.ServerKeys, after.ServerKeys);
    }

    // Escenario: anterior que falta
    [Fact]
    public async Task A_previous_certificate_path_that_does_not_exist_stops_the_host_with_certificate_missing_and_the_path()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await RingEncryptedWithAsync(a);
        var before = await SnapshotAsync(connectionString);
        var missing = Path.Combine(TestCertificates.NewDirectory(), "previous-1.pfx");

        var outcome = await RunHostToExitAsync(connectionString, a, missing);

        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains("certificate_missing", outcome.Output);
        Assert.Contains(missing, outcome.Output);
        Assert.Equal(before, await SnapshotAsync(connectionString), SnapshotComparer.Instance);
    }

    // Escenario: certificado caducado
    [Fact]
    public async Task An_expired_certificate_still_decrypts_the_ring_and_protects_new_data()
    {
        var expired = TestCertificates.CreateExpiredPfx(TestCertificates.NewDirectory());
        var connectionString = await NewDatabaseAsync();
        string jwks;
        string protectedBefore;
        await using (var first = await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: expired))
        {
            jwks = await first.JwksAsync();
            protectedBefore = Protector(first).Protect("antes");
        }

        await using var second = await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: expired);

        Assert.Equal(jwks, await second.JwksAsync());
        var protector = Protector(second);
        Assert.Equal("antes", protector.Unprotect(protectedBefore));
        Assert.Equal("nuevo", protector.Unprotect(protector.Protect("nuevo")));
        Assert.All(await RingXmlAsync(connectionString), xml => Assert.Contains(TestCertificates.RawDataBase64(expired), xml));
    }

    private static IDataProtector Protector(OidcTestHost host) =>
        host.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("DeviceCloud.Tests.KeyRing");

    // Escenario: rotación
    [Fact]
    public async Task With_B_current_and_A_previous_old_keys_decrypt_with_A_and_a_new_key_is_encrypted_with_B()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var b = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await NewDatabaseAsync();
        string jwks;
        string protectedWithA;
        await using (var first = await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: a))
        {
            jwks = await first.JwksAsync();
            protectedWithA = Protector(first).Protect("antes de rotar");
        }
        var oldRing = await RingXmlAsync(connectionString);

        await using var rotated = await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: b,
            settings: new Dictionary<string, string> { ["DataProtection:PreviousCertificatePaths:0"] = a });
        var now = DateTimeOffset.UtcNow;
        rotated.Factory.Services.GetRequiredService<IKeyManager>().CreateNewKey(now, now.AddDays(90));

        var ring = await RingXmlAsync(connectionString);
        var added = ring.Except(oldRing).ToList();
        Assert.Single(added);
        Assert.Contains(TestCertificates.RawDataBase64(b), added[0]);
        Assert.All(oldRing, xml => Assert.Contains(TestCertificates.RawDataBase64(a), xml));
        Assert.Equal(jwks, await rotated.JwksAsync());
        Assert.Equal("antes de rotar", Protector(rotated).Unprotect(protectedWithA));
    }

    [Fact]
    public async Task After_a_rotation_a_host_with_both_certificates_mounted_starts_again()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var b = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await RingEncryptedWithAsync(a);
        var settings = new Dictionary<string, string> { ["DataProtection:PreviousCertificatePaths:0"] = a };
        await using (var rotated = await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: b, settings: settings))
        {
            var now = DateTimeOffset.UtcNow;
            rotated.Factory.Services.GetRequiredService<IKeyManager>().CreateNewKey(now, now.AddDays(90));
        }

        // Without A the ring cannot be read any more: retiring it equals losing it (ADR-0046 point 7).
        var withoutA = await RunHostToExitAsync(connectionString, b);
        Assert.Contains("key_ring_certificate_mismatch", withoutA.Output);

        await using var again = await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: b, settings: settings);
        Assert.Contains("\"keys\"", await again.JwksAsync());
    }

    // Log al arrancar: huella y caducidad del actual, aviso por cada anterior que no usa ninguna clave
    [Fact]
    public async Task The_startup_log_names_the_current_certificate_and_warns_about_an_unused_previous_one()
    {
        var a = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var unused = TestCertificates.CreatePfx(TestCertificates.NewDirectory());
        var connectionString = await RingEncryptedWithAsync(a);
        var logs = new CapturingLoggerProvider();

        await using var host = await OidcTestHost.StartAsync(connectionString, harness: false, certificatePath: a, logProvider: logs,
            settings: new Dictionary<string, string> { ["DataProtection:PreviousCertificatePaths:0"] = unused });

        var messages = logs.Messages.ToList();
        Assert.Contains(messages, m => m.Contains(TestCertificates.Thumbprint(a)) && m.Contains("expires", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(messages, m => m.Contains(TestCertificates.Thumbprint(unused)) && m.Contains("no key", StringComparison.OrdinalIgnoreCase));
    }

    // Escenario: permiso denegado, sin vía remota (capa de integración: lista de endpoints del Host)
    [Fact]
    public async Task No_endpoint_of_the_Host_generates_reads_or_downloads_the_certificate()
    {
        var connectionString = await NewDatabaseAsync();
        await using var host = await OidcTestHost.StartAsync(connectionString, harness: false);

        var routes = host.Factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "").ToList();

        Assert.NotEmpty(routes);
        Assert.DoesNotContain(routes, r => r.Contains("keyring", StringComparison.OrdinalIgnoreCase)
                                           || r.Contains("certificate", StringComparison.OrdinalIgnoreCase)
                                           || r.Contains("dataprotection", StringComparison.OrdinalIgnoreCase)
                                           || r.Contains("secrets", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class SnapshotComparer : IEqualityComparer<Snapshot>
    {
        public static readonly SnapshotComparer Instance = new();
        public bool Equals(Snapshot? x, Snapshot? y) => x is not null && y is not null && x.Ring.SequenceEqual(y.Ring) && x.ServerKeys.SequenceEqual(y.ServerKeys);
        public int GetHashCode(Snapshot obj) => obj.Ring.Count;
    }
}
