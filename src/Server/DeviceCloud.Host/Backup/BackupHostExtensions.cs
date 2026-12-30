using DeviceCloud.Host.Settings;
using DeviceCloud.Api.Backup;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Restore;
using DeviceCloud.Backup.Application.Protocol;
using DeviceCloud.Backup.Application.Releases;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Infrastructure;
using DeviceCloud.Backup.Infrastructure.Releases;
using DeviceCloud.Backup.Infrastructure.Settings;

namespace DeviceCloud.Host.Backup;

public static class BackupHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Backup:ApplyMigrationsOnStartup";

    /// <summary>
    /// Registers the Backup settings (issue 0106): section <c>Backup</c> (environment variables <c>Backup__...</c>), validated at startup.
    /// With <c>ConnectionStrings:DeviceCloud</c> it also registers the persistence and applies the migrations at startup unless
    /// <c>Backup:ApplyMigrationsOnStartup</c> is false; without it the Host still runs (same decision as Storage and Identity).
    /// </summary>
    public static WebApplicationBuilder AddBackupModule(this WebApplicationBuilder builder)
    {
        builder.Services.AddBackupModule();
        builder.Services.AddBackupRequestLimits();
        builder.BindModuleOptions<BackupOptions>(BackupOptions.SectionName, new BackupSettingCatalog());

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;
        // These need IAuditLog, authorization or Storage, only present with the database.
        builder.Services.AddScoped<CheckDeviceSession>();
        builder.Services.AddScoped<CheckManageSession>();
        builder.Services.AddScoped<JobSupport>();
        builder.Services.AddScoped<CreateJob>();
        builder.Services.AddScoped<UpdateJob>();
        builder.Services.AddScoped<ManageJob>();
        builder.Services.AddScoped<QueryJobs>();
        builder.Services.AddScoped<GetDeviceJobs>();
        builder.Services.AddBackupApprovalOperations();
            builder.Services.AddScoped<RestoreAccess>();
            builder.Services.AddScoped<ListRestoreRoots>();
            builder.Services.AddScoped<ListRestoreEntries>();
            builder.Services.AddScoped<ListRestoreVersions>();
            builder.Services.AddSingleton<RestoreDownloadGate>();
            builder.Services.AddScoped<OpenRestoreContent>();
        builder.Services.AddSingleton<DeviceCloud.Backup.Application.Devices.AgentHeaderReader>();
        builder.Services.AddScoped<DeviceCloud.Backup.Application.Devices.RecordProtocolRejection>();
        builder.Services.AddScoped<RunTerminator>();
        builder.Services.AddScoped<OpenRun>();
        builder.Services.AddScoped<GetRun>();
        builder.Services.AddScoped<QueryRuns>();
        builder.Services.AddScoped<GetBackupOverview>();
        builder.Services.AddScoped<DeviceCloud.Backup.Contracts.IBackupQueries, BackupQueries>();
        builder.Services.AddScoped<CancelRun>();
        builder.Services.AddScoped<SubmitManifestBatch>();
        builder.Services.AddScoped<ReplanEntry>();
        builder.Services.AddScoped<CompleteRun>();
        builder.Services.AddScoped<UploadResultHandlers>();
        builder.Services.AddScoped<DeviceCloud.Ingest.Contracts.IIngestEventHandler<DeviceCloud.Ingest.Contracts.UploadCommitted>>(p => p.GetRequiredService<UploadResultHandlers>());
        builder.Services.AddScoped<DeviceCloud.Ingest.Contracts.IIngestEventHandler<DeviceCloud.Ingest.Contracts.UploadFailed>>(p => p.GetRequiredService<UploadResultHandlers>());
        builder.Services.AddScoped<ClosePlan>();
        builder.Services.AddScoped<DeviceCutHandlers>();
        builder.Services.AddScoped<DeviceCloud.Identity.Contracts.IIdentityEventHandler<DeviceCloud.Identity.Contracts.DeviceRevoked>>(p => p.GetRequiredService<DeviceCutHandlers>());
        builder.Services.AddScoped<DeviceCloud.Identity.Contracts.IIdentityEventHandler<DeviceCloud.Identity.Contracts.UserDeactivated>>(p => p.GetRequiredService<DeviceCutHandlers>());
        builder.Services.AddScoped<ReconcileDevices>();
        builder.Services.AddScoped<BackupMaintenance>();
        builder.Services.AddScoped<ReconcileDevicesPass>();
        builder.Services.AddHostedService<DeviceCloud.Jobs.Maintenance.ReconcileDevicesJobService>();
        builder.Services.AddSingleton<BackupReservationTracker>();
        builder.Services.AddScoped<ReservationExtender>();
        builder.Services.AddScoped<AbandonInactiveRuns>();
        builder.Services.AddScoped<ReconcileReservations>();
        builder.Services.AddScoped<PurgeRunEntries>();
        builder.Services.AddScoped<AbandonRunsPass>();
        builder.Services.AddScoped<ReconcileReservationsPass>();
        builder.Services.AddScoped<PurgeRunEntriesPass>();
        builder.Services.AddScoped<ExpirePendingDeletionsPass>();
        builder.Services.AddScoped<DetectOverdueJobs>();
        builder.Services.AddScoped<DetectOverdueJobsPass>();
        builder.Services.AddScoped<IMaintenancePass>(p => p.GetRequiredService<DetectOverdueJobsPass>());
        builder.Services.AddScoped<IMaintenancePass>(p => p.GetRequiredService<ReconcileDevicesPass>());
        builder.Services.AddScoped<IMaintenancePass>(p => p.GetRequiredService<AbandonRunsPass>());
        builder.Services.AddScoped<IMaintenancePass>(p => p.GetRequiredService<ReconcileReservationsPass>());
        builder.Services.AddScoped<IMaintenancePass>(p => p.GetRequiredService<PurgeRunEntriesPass>());
        builder.Services.AddScoped<IMaintenancePass>(p => p.GetRequiredService<ExpirePendingDeletionsPass>());
        builder.Services.AddHostedService<DeviceCloud.Jobs.Maintenance.AbandonRunsJobService>();
        builder.Services.AddHostedService<DeviceCloud.Jobs.Maintenance.ReconcileReservationsJobService>();
        builder.Services.AddHostedService<DeviceCloud.Jobs.Maintenance.PurgeRunEntriesJobService>();
        builder.Services.AddHostedService<DeviceCloud.Jobs.Maintenance.ExpirePendingDeletionsJobService>();
        builder.Services.AddHostedService<DeviceCloud.Jobs.Maintenance.DetectOverdueJobService>();
        builder.Services.AddSingleton<IMaintenanceLauncher, DeviceCloud.Jobs.Maintenance.BackgroundMaintenanceLauncher>();
        builder.Services.AddScoped<MaintenanceAdministration>();
        builder.Services.AddScoped<DeviceCloud.Backup.Application.PendingDeletions.ExpirePendingDeletions>();
        builder.Services.AddScoped<DeviceCloud.Backup.Application.PendingDeletions.ConfirmPendingDeletion>();
        builder.Services.AddScoped<DeviceCloud.Backup.Application.PendingDeletions.RejectPendingDeletion>();
        builder.Services.AddScoped<DeviceCloud.Backup.Application.PendingDeletions.QueryPendingDeletions>();
        builder.Services.AddScoped<ListPendingUploads>();
        builder.Services.AddScoped<ListActiveReservations>();
        builder.Services.AddScoped<DeviceCloud.Backup.Application.Health.GetBackupHealth>();
        builder.Services.AddScoped<DeviceCloud.Backup.Application.Devices.GetDeviceSettings>();
        builder.Services.AddScoped<DeviceCloud.Backup.Application.Devices.UpdateDeviceSettings>();
        builder.Services.AddSingleton<DeviceCloud.Backup.Application.Ports.IBackupLimits, BackupLimits>();
        builder.Services.Configure<AgentReleaseOptions>(builder.Configuration.GetSection(AgentReleaseOptions.SectionName));
        builder.Services.AddSingleton<FileSystemAgentReleaseCatalog>();
        builder.Services.AddSingleton<DeviceCloud.Backup.Application.Ports.IAgentReleaseCatalog>(p => p.GetRequiredService<FileSystemAgentReleaseCatalog>());
        builder.Services.AddHostedService<AgentReleaseValidationService>();
        builder.Services.AddScoped<AgentReleaseAccess>();
        builder.Services.AddScoped<GetAgentReleases>();
        builder.Services.AddScoped<DownloadAgentPackage>();
        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddBackupPersistence(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        if (applyMigrations)
            builder.Services.AddHostedService<BackupMigrationHostedService>();
        return builder;
    }

    /// <summary>Maps the Backup protocol endpoints (issue 0108: <c>GET /api/backup/protocol</c>). Like the other APIs, it does nothing without Identity and its persistence.</summary>
    public static WebApplication MapBackupApi(this WebApplication app)
    {
        if (app.Services.GetService<IIdentitySettings>() is null || string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString(ConnectionStringName)))
            return app;
        app.MapBackupProtocolEndpoints();
        app.MapBackupJobEndpoints();
        app.MapBackupDeviceJobEndpoints();
        app.MapBackupHealthEndpoints();
        app.MapBackupRunEndpoints();
        app.MapBackupPendingDeletionEndpoints();
        app.MapBackupMaintenanceEndpoints();
        app.MapBackupActiveReservationEndpoints();
        app.MapBackupDeviceSettingsEndpoints();
        app.MapAgentReleaseEndpoints();
        app.MapBackupRestoreEndpoints();
        return app;
    }
}

/// <summary>Applies the Backup migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class BackupMigrationHostedService(BackupMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}


/// <summary>Checks the agent packages in the background at startup (issue 0181), so that the first request does not wait for the hashes.</summary>
internal sealed class AgentReleaseValidationService(FileSystemAgentReleaseCatalog catalog) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        catalog.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The limits of Ingest and Storage that the validation of a manifest uses, read on each call (the settings can change).</summary>
internal sealed class BackupLimits(DeviceCloud.Ingest.Application.Ports.IIngestSettings ingest, DeviceCloud.Storage.Application.Settings.IStorageSettings storage)
    : DeviceCloud.Backup.Application.Ports.IBackupLimits
{
    public long MaxFileBytes => ingest.Current.MaxFileBytes;
    public int MaxNodeDepth => storage.Current.MaxNodeDepth;
}
