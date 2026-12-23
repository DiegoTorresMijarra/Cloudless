using DeviceCloud.Host.Settings;
using DeviceCloud.Upload;
using DeviceCloud.Ingest.Infrastructure;
using DeviceCloud.Backup.Infrastructure.Settings;
using DeviceCloud.Ingest.Infrastructure.Settings;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Host.Ingest;

public static class IngestHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Ingest:ApplyMigrationsOnStartup";

    /// <summary>
    /// Registers the Ingest settings (section <c>Ingest</c>, environment variables <c>Ingest__...</c>), validated at startup.
    /// With <c>ConnectionStrings:DeviceCloud</c> it also registers the persistence and the facades and applies the migrations at
    /// startup unless <c>Ingest:ApplyMigrationsOnStartup</c> is false; without it the Host still runs (same decision as Backup).
    /// </summary>
    public static WebApplicationBuilder AddIngestModule(this WebApplicationBuilder builder)
    {
        builder.Services.AddIngestModule();
        builder.BindModuleOptions<IngestOptions>(IngestOptions.SectionName, new IngestSettingCatalog());
        // One value, one place: the reservation horizon of Ingest is Backup's (RunInactivityTimeout + ReservationExpiryMargin, backup.md 6.12).
        builder.Services.AddOptions<IngestOptions>().Configure<IOptions<BackupOptions>>((ingest, backup) =>
        {
            ingest.ReservationHorizon = backup.Value.RunInactivityTimeout + backup.Value.ReservationExpiryMargin;
            ingest.ReservationExtendInterval = backup.Value.ReservationExtendInterval;
        });

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;
        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddIngestPersistence(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        builder.Services.AddIngestFacades();
        builder.Services.AddHostedService<DeviceCloud.Jobs.Maintenance.ExpireInactiveUploadsJobService>();
        builder.Services.AddHostedService<DeviceCloud.Jobs.Maintenance.CleanStagingJobService>();
        if (applyMigrations)
            builder.Services.AddHostedService<IngestMigrationHostedService>();
        return builder;
    }

    /// <summary>Maps <c>GET /api/uploads/{id}</c> and <c>POST /api/uploads/{id}/finalize</c>; like <c>MapBackupApi</c> it does nothing without the database.</summary>
    public static WebApplication MapUploadsApi(this WebApplication app)
    {
        if (app.Services.GetService<DeviceCloud.Identity.Application.Settings.IIdentitySettings>() is null || string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString(ConnectionStringName)))
            return app;
        app.MapUploadStatusEndpoints();
        DeviceCloud.Api.Uploads.IngestHealthEndpoints.MapIngestHealthEndpoints(app);
        DeviceCloud.Api.Uploads.InteractiveUploadEndpoints.MapInteractiveUploadEndpoints(app);
        return app;
    }
}

/// <summary>Applies the Ingest migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class IngestMigrationHostedService(IngestMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
