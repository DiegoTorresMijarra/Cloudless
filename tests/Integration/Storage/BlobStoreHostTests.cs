using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0046: the Host registers the FileSystem Blob store and fails to start on an unusable root path. It starts the whole Host, so it needs the PostgreSQL fixture.</summary>
public sealed class BlobStoreHostTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>, IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "devicecloud-host-blobs", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
        else if (File.Exists(_root))
            File.Delete(_root);
    }

    private WebApplicationFactory<Program> Host(string rootPath) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", fixture.ConnectionStringFor("postgres"));
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Audit:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Identity:PublicUrls:0", "https://nube.example.org");
            b.UseSetting("Storage:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Storage:BlobStore:Provider", "FileSystem");
            b.UseSetting("Storage:BlobStore:FileSystem:RootPath", rootPath);
        });

    [Fact]
    public async Task With_the_FileSystem_provider_the_host_registers_the_store_over_the_configured_root()
    {
        await using var factory = Host(_root);
        using var client = factory.CreateClient();

        var store = factory.Services.GetRequiredService<IBlobStore>();
        var content = new byte[] { 1, 2, 3, 4 };
        var hash = DeviceCloud.Storage.Domain.BlobHash.FromBytes(System.Security.Cryptography.SHA256.HashData(content));
        await store.PutAsync(hash, new MemoryStream(content), content.Length, CancellationToken.None);

        Assert.True(await store.ExistsAsync(hash, CancellationToken.None));
        Assert.True(File.Exists(Path.Combine(_root, hash.ToObjectKey().Replace('/', Path.DirectorySeparatorChar))));
    }

    // Escenario: ruta raíz no escribible. Runs the real Host as a process: Program turns the failure into a message and exit code 1.
    [Fact]
    public async Task An_unusable_root_path_stops_the_host_with_a_message_that_names_it_and_exit_code_1()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_root)!);
        await File.WriteAllTextAsync(_root, "not a directory");
        var info = new System.Diagnostics.ProcessStartInfo("dotnet", $"\"{Path.Combine(AppContext.BaseDirectory, "DeviceCloud.Host.dll")}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        info.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        info.Environment["ConnectionStrings__DeviceCloud"] = fixture.ConnectionStringFor("postgres");
        info.Environment["DataProtection__CertificatePath"] = DeviceCloud.Integration.Tests.Identity.TestCertificates.DefaultPath;
        info.Environment["Identity__PublicUrls__0"] = "https://nube.example.org";
        info.Environment["Identity__ApplyMigrationsOnStartup"] = "false";
        info.Environment["Audit__ApplyMigrationsOnStartup"] = "false";
        info.Environment["Storage__ApplyMigrationsOnStartup"] = "false";
        info.Environment["Storage__BlobStore__FileSystem__RootPath"] = _root;

        using var process = System.Diagnostics.Process.Start(info)!;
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
            Assert.Fail("The Host did not exit. Output: " + string.Concat(await output));
        }

        var text = string.Concat(await output);
        Assert.Equal(1, process.ExitCode);
        Assert.Contains("Device Cloud cannot start:", text);
        Assert.Contains(_root, text);
    }

    // Escenario: temporales huérfanos al arrancar
    [Fact]
    public async Task Old_orphan_temporary_files_disappear_when_the_host_starts_and_nothing_is_listed()
    {
        var content = new byte[] { 7, 7, 7 };
        var hash = DeviceCloud.Storage.Domain.BlobHash.FromBytes(System.Security.Cryptography.SHA256.HashData(content));
        var value = hash.ToString();
        var dir = Path.Combine(_root, "blobs", value[..2], value[2..4]);
        Directory.CreateDirectory(dir);
        var orphan = Path.Combine(dir, $"{value}.{Guid.NewGuid():N}.tmp");
        await File.WriteAllBytesAsync(orphan, content);
        File.SetLastWriteTimeUtc(orphan, DateTime.UtcNow.AddHours(-3));

        await using var factory = Host(_root);
        using var client = factory.CreateClient();
        var store = factory.Services.GetRequiredService<IBlobStore>();

        for (var i = 0; i < 100 && File.Exists(orphan); i++)
            await Task.Delay(50); // the cleanup runs in the background after the start
        Assert.False(File.Exists(orphan));
        Assert.False(await store.ExistsAsync(hash, CancellationToken.None));
        await foreach (var _ in store.ListAsync(CancellationToken.None))
            Assert.Fail("Nothing should be listed.");
    }

    [Fact]
    public async Task A_host_started_like_the_other_tests_writes_its_blobs_only_under_the_temporary_root()
    {
        var defaultRoot = "/data/blobs";
        var existedBefore = Directory.Exists(defaultRoot);

        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", fixture.ConnectionStringFor("postgres"));
            b.UseTemporaryBlobRoot();
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Audit:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Storage:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Identity:PublicUrls:0", "https://nube.example.org");
        });
        using var client = factory.CreateClient();

        var configured = factory.Services.GetRequiredService<DeviceCloud.Storage.Application.Settings.IStorageSettings>().Current.BlobStore.FileSystemRootPath;
        Assert.StartsWith(Path.GetTempPath().TrimEnd('/'), configured);
        Assert.True(Directory.Exists(configured));
        Assert.Equal(existedBefore, Directory.Exists(defaultRoot));
    }
}
