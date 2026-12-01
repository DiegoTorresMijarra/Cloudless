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
        builder.Services.AddHostedService<PersonalSpaceReconciliationHostedService>();
        return builder;
    }

    /// <summary>Maps the Space endpoints (issue 0050). Like the Identity API, it does nothing without the persistence it needs.</summary>
    public static WebApplication MapStorageApi(this WebApplication app)
    {
        if (app.Services.GetService<IIdentitySettings>() is null || string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString(ConnectionStringName)))
            return app;
        app.MapSpaceEndpoints();
        return app;
    }
}

/// <summary>
/// Creates the missing personal Spaces at start (issue 0051; periodic scheduling is issue 0060). A failure is logged and never aborts
/// the start, because the next start or a later <c>UserCreated</c> repairs it.
/// </summary>
internal sealed class PersonalSpaceReconciliationHostedService(IServiceScopeFactory scopes, ILogger<PersonalSpaceReconciliationHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var created = await scope.ServiceProvider.GetRequiredService<PersonalSpaces>().ReconcileAsync(cancellationToken);
            if (created > 0)
                logger.LogInformation("Reconciliation created {Count} missing personal Spaces.", created);
            var marks = await scope.ServiceProvider.GetRequiredService<OwnerInactivity>().ReconcileAsync(cancellationToken);
            if (marks > 0)
                logger.LogInformation("Reconciliation corrected {Count} owner-inactive marks.", marks);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The reconciliation of personal Spaces failed; it will run again at the next start.");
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
