using DeviceCloud.Identity.Infrastructure;

namespace DeviceCloud.Host.Identity;

public static class IdentityHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Identity:ApplyMigrationsOnStartup";

    /// <summary>
    /// Registers the Identity module (issue 0017). Without <c>ConnectionStrings:DeviceCloud</c> the module is not
    /// registered, so images and tests that run the Host without a database keep working until a later issue makes the
    /// database mandatory (decision of the agent). With a connection string, pending migrations are applied at startup
    /// unless <c>Identity:ApplyMigrationsOnStartup</c> is false; an unreachable database stops the Host with a clear message.
    /// </summary>
    public static WebApplicationBuilder AddIdentityModule(this WebApplicationBuilder builder)
    {
        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;

        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddIdentityModule(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
            builder.Configuration.GetSection("Identity:Argon2").Bind(o.Argon2);
        });
        if (applyMigrations)
            builder.Services.AddHostedService<IdentityMigrationHostedService>();
        return builder;
    }
}

/// <summary>Applies the Identity migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class IdentityMigrationHostedService(IdentityMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
