using DeviceCloud.Storage.Application.Confirmations;
using DeviceCloud.Host.Settings;
using DeviceCloud.Api.Security;
using DeviceCloud.Api.Storage;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Jobs.Maintenance;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Infrastructure;
using DeviceCloud.Storage.Infrastructure.Settings;

namespace DeviceCloud.Host.Storage;

public static class StorageHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Storage:ApplyMigrationsOnStartup";

    /// <summary>
    /// Registers the Storage settings (issue 0043): section <c>Storage</c> (environment variables <c>Storage__...</c>),
    /// validated at startup. With <c>ConnectionStrings:DeviceCloud</c> it also registers the persistence (issue 0044) and applies
    /// the migrations at startup unless <c>Storage:ApplyMigrationsOnStartup</c> is false; without it, images and tests that
    /// run the Host without a database keep working (same decision as Identity).
    /// </summary>
    public static WebApplicationBuilder AddStorageModule(this WebApplicationBuilder builder)
    {
        builder.Services.AddStorageModule();
        builder.BindModuleOptions<StorageOptions>(StorageOptions.SectionName, new StorageSettingCatalog());

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;
        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        var sharing = new SharingDeltaSettings(builder.Configuration.GetValue("Mcp:SharingDelta:MaxPrincipals", new SharingDeltaSettings().MaxPrincipals));
        if (sharing.MaxPrincipals is < SharingDeltaSettings.MinPrincipals or > SharingDeltaSettings.MaxAllowedPrincipals)
            throw new InvalidOperationException("Mcp:SharingDelta:MaxPrincipals must be between 10 and 5000.");
        builder.Services.AddSingleton(sharing);
        builder.Services.AddStoragePersistence(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        if (applyMigrations)
            builder.Services.AddHostedService<StorageMigrationHostedService>();
        // After the migrations (registration order). Repairs the personal Spaces whose UserCreated event was lost (issue 0051).
        builder.Services.AddHostedService<IdentityReconciliationHostedService>();
        // The periodic maintenance (issue 0060): retention, usage recalculation and reconciliation, and the queue of the manual runs.
        builder.Services.AddStorageJobs();
        return builder;
    }

    /// <summary>Maps the Space endpoints (issue 0050). Like the Identity API, it does nothing without the persistence it needs.</summary>
    public static WebApplication MapStorageApi(this WebApplication app)
    {
        if (app.Services.GetService<IIdentitySettings>() is null || string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString(ConnectionStringName)))
            return app;
        // Issue 0217: the Node and Storage REST API is closed to Device Sessions (the agent uses the backup protocol).
        var rest = app.MapGroup("").RequireNotDeviceSession((services, principal, source, ct) =>
            services.GetRequiredService<CheckStorageRestSession>().ExecuteAsync(principal, source, ct));
        rest.MapSpaceEndpoints();
        rest.MapNodeEndpoints();
        rest.MapQuotaEndpoints();
        rest.MapContentEndpoints();
        app.MapMaintenanceEndpoints();
        app.MapStorageHealthEndpoints();
        return app;
    }
}

/// <summary>
/// Reconciles Storage with Identity at start (the periodic runs are <c>ReconcileJobService</c>, issue 0060): creates the missing personal Spaces (issue 0051),
/// corrects the owner-inactive marks (issue 0067) and creates the missing DeviceRoots (issue 0054). It goes through <see cref="MaintenanceJobs"/> like every
/// other pass, so it leaves a <c>MaintenanceRun</c> and takes the lock of the kind. A failure is logged and never aborts the start, because the next pass
/// or a later event repairs it.
/// </summary>
internal sealed class IdentityReconciliationHostedService(IServiceScopeFactory scopes, ILogger<IdentityReconciliationHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var outcome = await scope.ServiceProvider.GetRequiredService<MaintenanceJobs>().RunScheduledAsync(MaintenanceKind.Reconcile, cancellationToken);
            if (outcome is null)
                logger.LogInformation("The reconciliation with Identity is already running elsewhere; it is skipped at start.");
            else
            {
                logger.LogInformation("Reconciliation at start: {Stats}.", string.Join(", ", outcome.Run.Stats.Select(s => $"{s.Key}={s.Value}")));
                foreach (var error in outcome.Errors)
                    logger.LogWarning(error, "A reconciliation step failed; it will run again at the next pass.");
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The reconciliation with Identity failed at start; it will run again at the next pass.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Applies the Storage migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class StorageMigrationHostedService(StorageMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
