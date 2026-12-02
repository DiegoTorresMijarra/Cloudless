using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0022 / ADR-0046: the Host process refuses to start without a usable installation certificate and reads an existing
/// ring in a new process from the PFX file alone (never from the X509 store). These tests start the real Host as a process.
/// </summary>
public sealed class DataProtectionCertificateStartupTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly string HostDll = Path.Combine(AppContext.BaseDirectory, "DeviceCloud.Host.dll");

    private async Task<string> NewDatabaseAsync()
    {
        var database = $"dpcert_{Guid.NewGuid():N}";
        await using var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        return fixture.ConnectionStringFor(database);
    }

    private static Process Start(string connectionString, string? certificatePath, int port)
    {
        var info = new ProcessStartInfo("dotnet", $"\"{HostDll}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        info.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        info.Environment["ConnectionStrings__DeviceCloud"] = connectionString;
        info.Environment["Storage__BlobStore__FileSystem__RootPath"] = TemporaryBlobRoot.NewPath();
        info.Environment["Identity__PublicUrls__0"] = "https://nube.example.org";
        info.Environment["Identity__Argon2__MemoryKiB"] = "19456";
        info.Environment["Identity__Argon2__Iterations"] = "2";
        if (certificatePath is not null)
            info.Environment["DataProtection__CertificatePath"] = certificatePath;
        else
            info.Environment.Remove("DataProtection__CertificatePath");
        return Process.Start(info)!;
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed record Outcome(int ExitCode, string Output);

    private static async Task<Outcome> RunToExitAsync(string connectionString, string? certificatePath)
    {
        using var process = Start(connectionString, certificatePath, FreePort());
        var output = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The Host did not exit: it should have refused to start.");
        }
        return new Outcome(process.ExitCode, string.Concat(await output));
    }

    private async Task AssertNoRingWrittenAsync(string connectionString)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("SELECT to_regclass('identity.data_protection_keys') IS NOT NULL", connection);
        var tableExists = (bool)(await command.ExecuteScalarAsync())!;
        if (!tableExists) return;
        await using var count = new Npgsql.NpgsqlCommand("SELECT count(*) FROM identity.data_protection_keys", connection);
        Assert.Equal(0L, (long)(await count.ExecuteScalarAsync())!);
    }

    // Escenario: certificado ausente
    [Fact]
    public async Task A_missing_certificate_stops_the_host_with_certificate_missing_and_the_path()
    {
        var connectionString = await NewDatabaseAsync();
        var path = Path.Combine(TestCertificates.NewDirectory(), "does-not-exist.pfx");

        var outcome = await RunToExitAsync(connectionString, path);

        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains("certificate_missing", outcome.Output);
        Assert.Contains(path, outcome.Output);
        await AssertNoRingWrittenAsync(connectionString);
    }

    [Fact]
    public async Task Without_any_certificate_setting_the_default_path_is_used_and_reported()
    {
        var outcome = await RunToExitAsync(await NewDatabaseAsync(), certificatePath: null);

        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains("certificate_missing", outcome.Output);
        Assert.Contains("/run/secrets/dataprotection_cert", outcome.Output);
    }

    // Escenario: certificado sin clave privada
    [Fact]
    public async Task A_certificate_without_private_key_stops_the_host_with_certificate_invalid()
    {
        var connectionString = await NewDatabaseAsync();
        var path = TestCertificates.CreatePublicOnlyPfx(TestCertificates.NewDirectory());

        var outcome = await RunToExitAsync(connectionString, path);

        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains("certificate_invalid", outcome.Output);
        Assert.Contains(path, outcome.Output);
        await AssertNoRingWrittenAsync(connectionString);
    }

    [Fact]
    public async Task A_certificate_that_is_not_RSA_stops_the_host_with_certificate_invalid()
    {
        var path = TestCertificates.CreateEcdsaPfx(TestCertificates.NewDirectory());

        var outcome = await RunToExitAsync(await NewDatabaseAsync(), path);

        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains("certificate_invalid", outcome.Output);
    }

    [Fact]
    public async Task A_file_that_is_not_a_PFX_stops_the_host_with_certificate_invalid()
    {
        var path = Path.Combine(TestCertificates.NewDirectory(), "garbage.pfx");
        await File.WriteAllTextAsync(path, "this is not a certificate");

        var outcome = await RunToExitAsync(await NewDatabaseAsync(), path);

        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains("certificate_invalid", outcome.Output);
    }

    // Escenario: descifrado en un proceso nuevo
    [Fact]
    public async Task A_new_process_with_the_same_pfx_decrypts_the_ring_and_publishes_the_same_keys()
    {
        var connectionString = await NewDatabaseAsync();
        var path = TestCertificates.CreatePfx(TestCertificates.NewDirectory());

        var first = await ServeAndGetJwksAsync(connectionString, path);
        var second = await ServeAndGetJwksAsync(connectionString, path);

        Assert.Contains("\"keys\"", first);
        Assert.Equal(first, second);
    }

    private static async Task<string> ServeAndGetJwksAsync(string connectionString, string certificatePath)
    {
        var port = FreePort();
        using var process = Start(connectionString, certificatePath, port);
        var output = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < deadline)
            {
                if (process.HasExited)
                    Assert.Fail($"The Host exited with {process.ExitCode}: {string.Concat(await output)}");
                try
                {
                    var response = await http.GetAsync("/.well-known/jwks");
                    if (response.IsSuccessStatusCode)
                        return await response.Content.ReadAsStringAsync();
                }
                catch (HttpRequestException)
                {
                    // not listening yet
                }
                await Task.Delay(500);
            }
            throw new TimeoutException("The Host did not answer /.well-known/jwks in 90 seconds.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }
}
