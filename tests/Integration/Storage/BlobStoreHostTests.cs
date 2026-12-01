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

    // Escenario: ruta raíz no escribible
    [Fact]
    public async Task An_unusable_root_path_stops_the_start_with_a_message_that_names_it()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_root)!);
        await File.WriteAllTextAsync(_root, "not a directory");
        await using var factory = Host(_root);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));

        var messages = new List<string>();
        for (Exception? e = error; e is not null; e = e.InnerException)
            messages.Add(e.Message);
        Assert.Contains(_root, string.Join(" | ", messages));
    }
}
