using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Backup.Application.Approvals;
using DeviceCloud.Settings.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Infrastructure.Events;
using DeviceCloud.Backup.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Backup.Infrastructure;

public static class BackupModule
{
    /// <summary>
    /// Registers the Backup settings. The Host binds the <c>Backup</c> section into <see cref="BackupOptions"/>
    /// (<c>Configure&lt;BackupOptions&gt;</c>); the module validates it when the Host starts.
    /// </summary>
    public static IServiceCollection AddBackupModule(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<BackupOptions>, BackupOptionsValidator>();
        services.AddOptions<BackupOptions>().ValidateOnStart();
        services.AddSingleton<IBackupSettings, BackupSettings>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingCatalogContribution, BackupSettingCatalog>());
        services.AddScoped<IBackupEventPublisher, InProcessBackupEventPublisher>();
        return services;
    }

    /// <summary>The approvable operations (approvals.md §3.2). Their use cases need the database, like the rest of the module (issue 0290).</summary>
    public static IServiceCollection AddBackupApprovalOperations(this IServiceCollection services)
    {
        services.AddScoped<IApprovalOperation, CreateJobApproval>();
        services.AddScoped<IApprovalOperation, UpdateJobApproval>();
        services.AddScoped<IApprovalOperation, DeleteJobApproval>();
        services.AddScoped<IApprovalOperation, CancelRunApproval>();
        return services;
    }
}
