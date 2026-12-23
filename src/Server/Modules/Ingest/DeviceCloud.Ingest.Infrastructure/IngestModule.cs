using DeviceCloud.Settings.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Infrastructure.Events;
using DeviceCloud.Ingest.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Ingest.Infrastructure;

public static class IngestModule
{
    /// <summary>
    /// Registers the Ingest settings, the event publisher and the facades. The Host binds the <c>Ingest</c> section into
    /// <see cref="IngestOptions"/>; the module validates it when the Host starts.
    /// </summary>
    public static IServiceCollection AddIngestModule(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<IngestOptions>, IngestOptionsValidator>();
        services.AddOptions<IngestOptions>().ValidateOnStart();
        services.AddSingleton<IIngestSettings, IngestSettings>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingCatalogContribution, IngestSettingCatalog>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingRuleContribution, IngestSettingRules>());
        services.AddScoped<IIngestEventPublisher, InProcessIngestEventPublisher>();
        return services;
    }

    /// <summary>The facades and the staging store: they need the persistence ports (<see cref="IngestPersistenceModule"/>).</summary>
    public static IServiceCollection AddIngestFacades(this IServiceCollection services)
    {
        services.AddScoped<IIngestUploads, IngestUploadsService>();
        services.AddScoped<IIngestQueries, IngestQueriesService>();
        services.AddScoped<DeviceCloud.Ingest.Application.Health.GetIngestHealth>();
        services.AddScoped<DeviceCloud.Ingest.Application.Interactive.RegisterInteractiveUploads>();
        services.AddScoped<DeviceCloud.Ingest.Application.Interactive.CancelInteractiveUploads>();
        services.AddScoped<DeviceCloud.Ingest.Application.Interactive.GetUploadLimits>();
        services.AddScoped<DeviceCloud.Ingest.Application.Tus.ITusUploads, DeviceCloud.Ingest.Application.Tus.TusUploadsService>();
        services.AddScoped<DeviceCloud.Ingest.Application.Finalization.IUploadFinalizer, DeviceCloud.Ingest.Application.Finalization.UploadFinalizer>();
        services.AddScoped<DeviceCloud.Ingest.Application.Status.IGetUploadStatus, DeviceCloud.Ingest.Application.Status.GetUploadStatus>();
        services.AddScoped<DeviceCloud.Ingest.Application.Status.IRetryFinalize, DeviceCloud.Ingest.Application.Status.RetryFinalize>();
        services.AddScoped<DeviceCloud.Ingest.Application.Maintenance.ExpireInactiveUploads>();
        services.AddScoped<DeviceCloud.Ingest.Application.Maintenance.CleanStaging>();
        services.AddScoped<DeviceCloud.Ingest.Application.Maintenance.IngestMaintenance>();
        services.AddSingleton<DeviceCloud.Ingest.Application.Maintenance.IngestMaintenanceSchedule>();
        services.AddScoped<DeviceCloud.Ingest.Application.Maintenance.ExpireInactiveUploadsPass>();
        services.AddScoped<DeviceCloud.Ingest.Application.Maintenance.CleanStagingPass>();
        services.AddSingleton<DeviceCloud.Ingest.Application.Finalization.ReservationExtensionTracker>();
        services.AddSingleton<DeviceCloud.Ingest.Application.Tus.IUploadConcurrencyGate, DeviceCloud.Ingest.Application.Tus.UploadConcurrencyGate>();
        services.AddSingleton<IUploadStagingStore>(sp =>
            new Staging.LocalDiskUploadStagingStore(sp.GetRequiredService<IIngestSettings>().Current.StagingRootPath));
        return services;
    }
}
