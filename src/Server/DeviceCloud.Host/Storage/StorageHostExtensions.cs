using DeviceCloud.Api.Storage;
using DeviceCloud.Identity.Application.Settings;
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
        builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;
        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddStoragePersistence(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        if (applyMigrations)
            builder.Services.AddHostedService<StorageMigrationHostedService>();
        // After the migrations (registration order). Repairs the personal Spaces whose UserCreated event was lost (issue 0051).
        builder.Services.AddHostedService<IdentityReconciliationHostedService>();
        return builder;
    }

    /// <summary>Maps the Space endpoints (issue 0050). Like the Identity API, it does nothing without the persistence it needs.</summary>
    public static WebApplication MapStorageApi(this WebApplication app)
    {
        if (app.Services.GetService<IIdentitySettings>() is null || string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString(ConnectionStringName)))
            return app;
        app.MapSpaceEndpoints();
        app.MapNodeEndpoints();
        app.MapQuotaEndpoints();
        app.MapContentEndpoints();
        return app;
    }
}

/// <summary>
/// Reconciles Storage with Identity at start (periodic scheduling is issue 0060): creates the missing personal Spaces (issue 0051), the missing DeviceRoots (issue 0054) and
/// corrects the owner-inactive marks (issue 0067). Each reconciliation has its own <c>try</c>: a failure is logged and neither aborts the
/// start nor skips the other, because the next start or a later event repairs it.
/// </summary>
internal sealed class IdentityReconciliationHostedService(IServiceScopeFactory scopes, ILogger<IdentityReconciliationHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await RunAsync("personal Spaces", async (sp, ct) =>
        {
            var created = await sp.GetRequiredService<PersonalSpaces>().ReconcileAsync(ct);
            if (created > 0)
                logger.LogInformation("Reconciliation created {Count} missing personal Spaces.", created);
        }, cancellationToken);
        await RunAsync("owner-inactive marks", async (sp, ct) =>
        {
            var marks = await sp.GetRequiredService<OwnerInactivity>().ReconcileAsync(ct);
            if (marks > 0)
                logger.LogInformation("Reconciliation corrected {Count} owner-inactive marks.", marks);
        }, cancellationToken);
        // After the personal Spaces: a DeviceRoot goes under the root of the personal Space (issue 0054).
        await RunAsync("DeviceRoots", async (sp, ct) =>
        {
            var created = await sp.GetRequiredService<DeviceCloud.Storage.Application.Devices.DeviceRoots>().ReconcileAsync(ct);
            if (created > 0)
                logger.LogInformation("Reconciliation created {Count} missing DeviceRoots.", created);
        }, cancellationToken);
    }

    private async Task RunAsync(string what, Func<IServiceProvider, CancellationToken, Task> reconcile, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await reconcile(scope.ServiceProvider, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The reconciliation of {What} failed; it will run again at the next start.", what);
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
