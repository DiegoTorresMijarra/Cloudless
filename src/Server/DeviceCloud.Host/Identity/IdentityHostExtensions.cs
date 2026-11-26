using DeviceCloud.Api.Setup;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Infrastructure;
using DeviceCloud.Identity.Infrastructure.Setup;
using DeviceCloud.Identity.Infrastructure.Settings;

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
        });
        // Section "Identity" (environment variables Identity__...): settings of issue 0019, validated at startup.
        builder.Services.Configure<IdentityOptions>(builder.Configuration.GetSection(IdentityOptions.SectionName));
        if (applyMigrations)
            builder.Services.AddHostedService<IdentityMigrationHostedService>();
        // After the migrations (hosted services start in registration order): prints the installation code if needed.
        builder.Services.AddHostedService<InstallationCodeHostedService>();
        builder.Services.AddDeviceCloudRateLimiting();
        return builder;
    }

    /// <summary>Maps the REST endpoints of Identity (issue 0021: setup). A no-op when the module is not registered.</summary>
    public static WebApplication MapIdentityApi(this WebApplication app)
    {
        if (app.Services.GetService<IIdentitySettings>() is null)
            return app;
        app.UseRateLimiter(); // registered together with the module (AddDeviceCloudRateLimiting)
        app.MapSetupEndpoints();
        return app;
    }
}

/// <summary>
/// While the first start is pending, issues a new installation code on every start and prints it to standard output
/// (never through <c>ILogger</c>, Q23). If the database cannot be asked, the code is issued anyway: failing closed is
/// harmless, because <c>CompleteSetup</c> still refuses when the Installation exists.
/// </summary>
internal sealed class InstallationCodeHostedService(
    IServiceScopeFactory scopes, InstallationCodeStore store, IInstallationCodeOutput output, ILogger<InstallationCodeHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var completed = false;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            completed = await scope.ServiceProvider.GetRequiredService<IInstallationRepository>().IsCompletedAsync(cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("Could not check whether the first start was completed ({Error}); issuing an installation code anyway.", e.GetType().Name);
        }

        if (completed) return;
        output.Write(store.Issue());
        logger.LogInformation("First start pending: the installation code was written to the standard output of the server.");
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        store.Invalidate();
        return Task.CompletedTask;
    }
}

/// <summary>Applies the Identity migrations before the Host starts serving; a failure aborts the startup.</summary>
internal sealed class IdentityMigrationHostedService(IdentityMigrator migrator) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => migrator.MigrateAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
