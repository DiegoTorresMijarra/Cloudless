using DeviceCloud.Audit.Infrastructure;
using DeviceCloud.Jobs.Maintenance;

namespace DeviceCloud.Host.Audit;

public static class AuditHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Audit:ApplyMigrationsOnStartup";

    /// <summary>
    /// Registers the Audit module (issue 0020) on the same <c>ConnectionStrings:DeviceCloud</c> as Identity and, like it,
    /// only when that connection string exists. Pending migrations are applied at startup unless
    /// <c>Audit:ApplyMigrationsOnStartup</c> is false; an unreachable database stops the Host with a clear message.
    /// </summary>
    public static WebApplicationBuilder AddAuditModule(this WebApplicationBuilder builder)
    {
        // Settings first: an invalid window stops the Host even without a database (issue 0089).
        builder.Services.AddAuditSettings();
        builder.Services.Configure<AuditAggregationOptions>(builder.Configuration.GetSection(AuditAggregationOptions.SectionName));

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;

        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddAuditModule(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        builder.Services.AddHostedService<PurgeExpiredAuditJobService>();
        if (applyMigrations)
            builder.Services.AddHostedService<AuditMigrationHostedService>();
        return builder;
    }
}

/// <summary>Applies the Audit migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class AuditMigrationHostedService(AuditMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
