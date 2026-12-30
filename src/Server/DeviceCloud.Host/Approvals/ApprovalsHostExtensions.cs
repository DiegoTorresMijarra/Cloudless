using DeviceCloud.Approvals.Infrastructure;
using DeviceCloud.Approvals.Infrastructure.Settings;

namespace DeviceCloud.Host.Approvals;

public static class ApprovalsHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Approvals:ApplyMigrationsOnStartup";

    /// <summary>
    /// Registers the Approvals settings (issue 0270): section <c>Approvals</c> (environment variables <c>Approvals__...</c>),
    /// validated at startup. With <c>ConnectionStrings:DeviceCloud</c> it also registers the persistence and applies the
    /// migrations at startup unless <c>Approvals:ApplyMigrationsOnStartup</c> is false.
    /// </summary>
    public static WebApplicationBuilder AddApprovalsModule(this WebApplicationBuilder builder)
    {
        builder.Services.AddApprovalsModule();
        builder.Services.Configure<ApprovalsOptions>(builder.Configuration.GetSection(ApprovalsOptions.SectionName));

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;
        builder.Services.AddApprovalsPersistence(o => o.ConnectionString = connectionString);
        builder.Services.AddApprovalsUseCases();
        if (builder.Configuration.GetValue(ApplyMigrationsKey, true))
            builder.Services.AddHostedService<ApprovalsMigrationHostedService>();
        return builder;
    }
}

/// <summary>Applies the Approvals migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class ApprovalsMigrationHostedService(ApprovalsMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
