using DeviceCloud.Settings.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Infrastructure.Events;
using DeviceCloud.Storage.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Storage.Infrastructure;

public static class StorageModule
{
    /// <summary>
    /// Registers the Storage settings (issue 0043). The Host binds the <c>Storage</c> section into <see cref="StorageOptions"/>
    /// (<c>Configure&lt;StorageOptions&gt;</c>); the module validates it when the Host starts.
    /// </summary>
    public static IServiceCollection AddStorageModule(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<StorageOptions>, StorageOptionsValidator>();
        services.AddOptions<StorageOptions>().ValidateOnStart();
        services.AddSingleton<IStorageSettings, StorageSettings>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<DeviceCloud.Storage.Application.Ports.IContentTicketStore, Content.InMemoryContentTicketStore>();
        services.AddSingleton<DeviceCloud.Storage.Application.Nodes.ZipDownloadLimiter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingCatalogContribution, StorageSettingCatalog>());
        // Ahead of the persistence defaults (TryAdd): the real EXIF reader with the configured limit (issue 0279).
        services.AddScoped(sp => sp.GetRequiredService<IStorageSettings>().Current.Metadata);
        services.AddScoped<DeviceCloud.Storage.Application.Ports.IImageMetadataReader, Imaging.ExifImageMetadataReader>();
        services.AddScoped<IStorageEventPublisher, InProcessStorageEventPublisher>();
        return services;
    }
}
