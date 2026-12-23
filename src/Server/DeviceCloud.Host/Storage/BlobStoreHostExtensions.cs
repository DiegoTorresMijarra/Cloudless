using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Settings;

namespace DeviceCloud.Host.Storage;

public static class BlobStoreHostExtensions
{
    /// <summary>
    /// Registers the <see cref="IBlobStore"/> adapter chosen by <c>Storage:BlobStore:Provider</c> (issue 0046). FileSystem is the
    /// default and lives under <c>Storage:BlobStore:FileSystem:RootPath</c>; the store is created when the Host starts, so an
    /// unusable root path stops the start with a message that names it. Like the persistence, it is only registered with
    /// <c>ConnectionStrings:DeviceCloud</c> (a Host without a database stores no Blobs). With <c>Provider=S3</c> a factory that throws <see cref="NotSupportedException"/> is registered until issue 0047 (it fails fast).
    /// </summary>
    public static WebApplicationBuilder AddBlobStore(this WebApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString(StorageHostExtensions.ConnectionStringName)))
            return builder;

        builder.Services.AddSingleton<IBlobStore>(sp =>
        {
            var settings = sp.GetRequiredService<IStorageSettings>().Current.BlobStore;
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DeviceCloud.Storage.BlobStore");
            return settings.Provider switch
            {
                BlobStoreProvider.FileSystem => new FileSystemBlobStore(settings.FileSystemRootPath, e => logger.LogWarning(e, "Cleaning orphan temporary Blob files failed; the Host keeps running.")),
                _ => throw new NotSupportedException($"The Blob store provider {settings.Provider} is not registered yet (issue 0047)."),
            };
        });
        builder.Services.AddSingleton<IBlobStoreCapacityProbe>(sp =>
        {
            var settings = sp.GetRequiredService<IStorageSettings>().Current.BlobStore;
            return settings.Provider == BlobStoreProvider.FileSystem
                ? new FileSystemBlobStoreCapacityProbe(settings.FileSystemRootPath)
                : new UnknownBlobStoreCapacityProbe();
        });
        builder.Services.AddHostedService<BlobStoreStartupService>();
        return builder;
    }

    /// <summary>Resolves the store at startup so that a configuration error fails the start instead of the first upload.</summary>
    private sealed class BlobStoreStartupService(IServiceProvider services) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _ = services.GetRequiredService<IBlobStore>();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
