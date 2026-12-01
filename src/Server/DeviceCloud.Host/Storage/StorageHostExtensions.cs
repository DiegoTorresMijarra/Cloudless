using DeviceCloud.Storage.Infrastructure;
using DeviceCloud.Storage.Infrastructure.Settings;

namespace DeviceCloud.Host.Storage;

public static class StorageHostExtensions
{
    /// <summary>
    /// Registers the Storage settings (issue 0043): section <c>Storage</c> (environment variables <c>Storage__...</c>),
    /// validated at startup. It needs no database, so it is always registered.
    /// </summary>
    public static WebApplicationBuilder AddStorageModule(this WebApplicationBuilder builder)
    {
        builder.Services.AddStorageModule();
        builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));
        return builder;
    }
}
