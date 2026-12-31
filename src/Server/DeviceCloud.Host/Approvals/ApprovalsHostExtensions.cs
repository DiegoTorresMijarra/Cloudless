using DeviceCloud.Api.Approvals;
using DeviceCloud.Approvals.Infrastructure;
using DeviceCloud.Approvals.Infrastructure.Settings;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Jobs.Maintenance;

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
        builder.Services.Configure<ConfirmationOptions>(builder.Configuration.GetSection(ConfirmationOptions.SectionName));

        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;
        builder.Services.AddApprovalsPersistence(o => o.ConnectionString = connectionString);
        builder.Services.AddApprovalsUseCases();
        if (builder.Configuration.GetValue(ApplyMigrationsKey, true))
            builder.Services.AddHostedService<ApprovalsMigrationHostedService>();
        // After the migrations: hosted services start in the order of registration.
        builder.Services.AddHostedService<MarkInterruptedApprovalsJobService>();
        builder.Services.AddHostedService<ExpireApprovalsJobService>();
        builder.Services.AddHostedService<CancelInactiveCredentialsJobService>();
        builder.Services.AddHostedService<PurgeApprovalsJobService>();
        return builder;
    }
}

public static class ApprovalsApiExtensions
{
    /// <summary>The REST API of approvals.md section 10; only with the persistence registered and Identity to authenticate.</summary>
    public static WebApplication MapApprovalsApi(this WebApplication app)
    {
        if (app.Services.GetService<IIdentitySettings>() is null
            || string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString(ApprovalsHostExtensions.ConnectionStringName)))
            return app;
        app.MapApprovalEndpoints();
        return app;
    }
}

/// <summary>Applies the Approvals migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class ApprovalsMigrationHostedService(ApprovalsMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
