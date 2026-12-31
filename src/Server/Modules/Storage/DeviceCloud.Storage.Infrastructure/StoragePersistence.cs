using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace DeviceCloud.Storage.Infrastructure;

/// <summary>Persistence settings of the module. The connection string is the only mandatory value.</summary>
public sealed class StoragePersistenceOptions
{
    public string ConnectionString { get; set; } = "";

    /// <summary>Apply pending migrations when the Host starts. Configuration key <c>Storage:ApplyMigrationsOnStartup</c>.</summary>
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

public static class StoragePersistenceModule
{
    /// <summary>Registers the <c>storage</c> schema context, the repositories, the unit of work and the migrator (issue 0044).</summary>
    public static IServiceCollection AddStoragePersistence(this IServiceCollection services, Action<StoragePersistenceOptions> configure)
    {
        var options = new StoragePersistenceOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Storage: a PostgreSQL connection string is required.");

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IStorageLockHook, NoStorageLockHook>();
        services.AddDbContext<StorageDbContext>(o => o.UseNpgsql(options.ConnectionString,
            npgsql => npgsql.MigrationsHistoryTable(StorageDbContext.MigrationsHistoryTable, StorageDbContext.Schema)));
        services.AddScoped<ISpaceRepository, SpaceRepository>();
        services.AddScoped<INodeRepository, NodeRepository>();
        services.AddScoped<DeviceCloud.Storage.Application.Ports.INodeSearch, NodeSearch>();
        services.AddScoped<IStorageUnitOfWork, StorageUnitOfWork>();
        services.AddScoped<IStorageReadSnapshot, StorageUnitOfWork>();
        services.AddScoped<DeviceCloud.Storage.Application.Ports.ISpaceContentPurger>(sp => (DeviceCloud.Storage.Application.Ports.ISpaceContentPurger)sp.GetRequiredService<INodeRepository>());
        services.AddScoped<DeviceCloud.Storage.Contracts.IStorageQueries, StorageQueries>();
        services.AddScoped<DeviceCloud.Storage.Application.Authorization.NodeAccessGuard>();
        services.AddScoped<DeviceCloud.Storage.Application.Authorization.CheckStorageRestSession>();
        services.AddDataProtection();
        services.AddSingleton<DeviceCloud.Storage.Application.Ports.ICursorProtector, DataProtectionCursorProtector>();
        services.AddScoped<IFileVersionRepository, FileVersionRepository>();
        services.AddScoped<INodeVersioningOverrideRepository, NodeVersioningOverrideRepository>();
        services.AddScoped<IBlobIndex, BlobIndex>();
        services.AddScoped<IIngestionReads, IngestionReads>();
        services.AddScoped<IUsageCounterStore, UsageCounterStore>();
        services.AddScoped<IUserQuotaRepository, UserQuotaRepository>();
        services.AddScoped<IQuotaReservationRepository, QuotaReservationRepository>();
        services.AddScoped<DeviceCloud.Storage.Application.Authorization.StorageAdministrationGate>();
        services.AddScoped<DeviceCloud.Storage.Application.Spaces.SpaceUseCases>();
        services.AddScoped<DeviceCloud.Storage.Application.Quota.StorageQuotas>();
        services.AddScoped<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.NodeUseCases>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.ListAccessibleRoots>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.NodePathLookup>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.SearchNodes>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.GetStorageLimits>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.NodeMoves>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.NodeTrash>();
        services.AddScoped<DeviceCloud.Storage.Application.Versions.VersioningPolicies>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.NodeContent>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.ReadTextContent>();
        services.TryAddSingleton(new DeviceCloud.Storage.Application.Nodes.ImageMetadataSettings());
        services.TryAddSingleton<DeviceCloud.Storage.Application.Ports.IImageMetadataReader, DeviceCloud.Storage.Application.Ports.NullImageMetadataReader>();
        services.AddSingleton<DeviceCloud.Storage.Application.Ports.IImageDimensionsReader, Imaging.SkiaImageDimensionsReader>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.GetFileMetadata>();
        services.AddScoped<DeviceCloud.Storage.Application.Ports.IRestoreTreeReads, RestoreTreeReads>();
        services.AddScoped<DeviceCloud.Storage.Contracts.IStorageRestoreReads, DeviceCloud.Storage.Application.Nodes.RestoreReads>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.ContentTickets>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.ZipDownloads>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.VersionManagement>();
        // The approvable operations of the destructive actions (issue 0284, approvals.md 3.2).
        services.AddScoped<DeviceCloud.Storage.Application.Confirmations.DescribeApprovalTargets>();
        services.AddScoped<DeviceCloud.Storage.Application.Confirmations.NodeApprovalChecks>();
        services.TryAddSingleton(new DeviceCloud.Storage.Application.Confirmations.SharingDeltaSettings());
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Storage.Application.Confirmations.MoveNodeApproval>();
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Storage.Application.Confirmations.TrashNodeApproval>();
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Storage.Application.Confirmations.DeleteVersionApproval>();
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Storage.Application.Confirmations.PurgeTrashedNodeApproval>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.StorageIngestion>();
        services.AddScoped<DeviceCloud.Storage.Contracts.IStorageIngestion>(provider =>
            provider.GetRequiredService<DeviceCloud.Storage.Application.Nodes.StorageIngestion>());
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.WriteInlineFile>();
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Storage.Application.Confirmations.WriteInlineFileApproval>();
        services.AddScoped<DeviceCloud.Approvals.Contracts.IApprovalOperation, DeviceCloud.Storage.Application.Confirmations.RestoreVersionApproval>();
        services.AddScoped<DeviceCloud.Identity.Contracts.IIdentityEventHandler<DeviceCloud.Identity.Contracts.UserCreated>, DeviceCloud.Storage.Application.Spaces.UserCreatedHandler>();
        services.AddScoped<DeviceCloud.Storage.Application.Ports.IDeviceRootRepository, DeviceRootRepository>();
        services.AddScoped<DeviceCloud.Storage.Application.Devices.DeviceRoots>();
        services.AddScoped<DeviceCloud.Storage.Contracts.IDeviceRootProvisioning, DeviceCloud.Storage.Application.Devices.DeviceRootProvisioning>();
        services.AddScoped<DeviceCloud.Identity.Contracts.IIdentityEventHandler<DeviceCloud.Identity.Contracts.DeviceLinked>, DeviceCloud.Storage.Application.Devices.DeviceLinkedHandler>();
        services.AddScoped<DeviceCloud.Storage.Application.Spaces.OwnerInactivity>();
        services.AddScoped<DeviceCloud.Storage.Application.Spaces.ReassignUserSpaces>();
        services.AddScoped<DeviceCloud.Identity.Contracts.IIdentityEventHandler<DeviceCloud.Identity.Contracts.UserDeactivated>, DeviceCloud.Storage.Application.Spaces.UserDeactivatedHandler>();
        services.AddScoped<DeviceCloud.Identity.Contracts.IIdentityEventHandler<DeviceCloud.Identity.Contracts.UserReactivated>, DeviceCloud.Storage.Application.Spaces.UserReactivatedHandler>();
        services.AddScoped<IMaintenanceRunRepository, MaintenanceRunRepository>();
        services.AddSingleton<IMaintenanceLock, MaintenanceLock>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.RunRetention>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.PurgeTrash>();
        services.AddScoped<DeviceCloud.Storage.Application.Quota.QuotaReservationReleaser>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.ExpireQuotaReservations>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.IMaintenanceJob, DeviceCloud.Storage.Application.Maintenance.QuotaReservationsMaintenanceJob>();
        services.AddScoped<DeviceCloud.Storage.Application.Spaces.SpaceDeletion>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.IMaintenanceJob, DeviceCloud.Storage.Application.Maintenance.SpaceDeletionMaintenanceJob>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.CollectGarbage>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.IMaintenanceJob, DeviceCloud.Storage.Application.Maintenance.GcMaintenanceJob>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.IMaintenanceJob, DeviceCloud.Storage.Application.Maintenance.TrashPurgeMaintenanceJob>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.ReconcileWithIdentity>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.IMaintenanceJob, DeviceCloud.Storage.Application.Maintenance.RetentionMaintenanceJob>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.IMaintenanceJob, DeviceCloud.Storage.Application.Maintenance.UsageRecomputeMaintenanceJob>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.IMaintenanceJob, DeviceCloud.Storage.Application.Maintenance.ReconcileMaintenanceJob>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.MaintenanceJobs>();
        services.AddScoped<DeviceCloud.Storage.Application.Maintenance.MaintenanceAdministration>();
        services.AddScoped<IThumbnailRepository, ThumbnailRepository>();
        // The Host registers the probe of its Blob store; without one the capacity is unknown.
        services.TryAddSingleton<IBlobStoreCapacityProbe, UnknownBlobStoreCapacityProbe>();
        services.AddScoped<DeviceCloud.Storage.Application.Health.GetStorageHealth>();
        services.TryAddSingleton<IThumbnailGenerator, DeviceCloud.Storage.Infrastructure.Imaging.ImageThumbnailGenerator>();
        services.AddSingleton<DeviceCloud.Storage.Application.Nodes.AbandonedDecodes>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.ProcessThumbnails>();
        services.AddScoped<DeviceCloud.Storage.Application.Nodes.NodeThumbnails>();
        services.AddScoped<DeviceCloud.Storage.Contracts.IStorageEventHandler<DeviceCloud.Storage.Contracts.FileVersionCreated>, DeviceCloud.Storage.Application.Nodes.FileVersionCreatedThumbnailHandler>();
        services.AddSingleton<StorageMigrator>();
        return services;
    }
}

public sealed class StorageMigrator(IServiceScopeFactory scopes, StoragePersistenceOptions options)
{
    public async Task MigrateAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            await db.Database.MigrateAsync(ct);
        }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException
                                      || e.InnerException is NpgsqlException or System.Net.Sockets.SocketException)
        {
            var b = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            throw new InvalidOperationException(
                $"Storage: cannot connect to PostgreSQL at {b.Host}:{b.Port} (database '{b.Database}') to apply the migrations. " +
                "Check ConnectionStrings:DeviceCloud and that the database is running, or set Storage:ApplyMigrationsOnStartup=false. " +
                $"Cause: {(e.InnerException ?? e).Message}", e);
        }
    }
}
