using DeviceCloud.Api.Storage;
using DeviceCloud.Authorization.Infrastructure;
using DeviceCloud.Jobs.Maintenance;
using DeviceCloud.Authorization.Infrastructure.Settings;

namespace DeviceCloud.Host.Storage;

public static class AuthorizationHostExtensions
{
    public const string ApplyMigrationsKey = "Authorization:ApplyMigrationsOnStartup";

    /// <summary>
    /// Registers the <c>Authorization</c> settings (section <c>Authorization</c>, environment variables <c>Authorization__...</c>), validated when the Host
    /// starts (issue 0076). With <c>ConnectionStrings:DeviceCloud</c> it also registers <c>IAuthorizationService</c> (ACL with inheritance, issue 0077),
    /// the persistence of groups, ACLs and assignments, and applies its migrations at startup unless <c>Authorization:ApplyMigrationsOnStartup</c> is false.
    /// Without a connection string, images and tests that run the Host without a database keep working.
    /// </summary>
    public static WebApplicationBuilder AddAuthorizationModule(this WebApplicationBuilder builder)
    {
        builder.Services.AddAuthorizationSettings();
        builder.Services.Configure<AuthorizationOptions>(builder.Configuration.GetSection(AuthorizationOptions.SectionName));

        var connectionString = builder.Configuration.GetConnectionString(StorageHostExtensions.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;
        builder.Services.AddAuthorizationModule();
        builder.Services.AddDeniedNodeTracking();
        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddAuthorizationPersistence(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        if (applyMigrations)
            builder.Services.AddHostedService<AuthorizationMigrationHostedService>();
        builder.Services.AddHostedService<ReconcileAclJobService>();
        return builder;
    }
}

/// <summary>Applies the Authorization migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class AuthorizationMigrationHostedService(AuthorizationMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
