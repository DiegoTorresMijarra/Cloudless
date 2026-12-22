using DeviceCloud.Settings.Application;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace DeviceCloud.Settings.Infrastructure;

public sealed class SettingsPersistenceOptions
{
    public string ConnectionString { get; set; } = "";
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

public sealed class SettingsMigrator(IServiceScopeFactory scopes, SettingsPersistenceOptions options)
{
    public async Task MigrateAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SettingsDbContext>();
            await db.Database.MigrateAsync(ct);
        }
        catch (Exception e) when (e is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException
                                      || e.InnerException is NpgsqlException or System.Net.Sockets.SocketException)
        {
            var b = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            throw new InvalidOperationException(
                $"Settings: cannot connect to PostgreSQL at {b.Host}:{b.Port} (database '{b.Database}') to apply the migrations. " +
                "Check ConnectionStrings:DeviceCloud and that the database is running, or set Settings:ApplyMigrationsOnStartup=false. " +
                $"Cause: {(e.InnerException ?? e).Message}", e);
        }
    }
}

public static class SettingsPersistenceModule
{
    /// <summary>
    /// Registers the <c>settings</c> schema, its adapters, the snapshot and the configuration source. The host registers
    /// <c>IConfiguration</c>; the modules register their <see cref="ISettingCatalogContribution"/> and <see cref="ISettingRuleContribution"/>.
    /// </summary>
    public static IServiceCollection AddSettingsPersistence(this IServiceCollection services, Action<SettingsPersistenceOptions> configure)
    {
        var options = new SettingsPersistenceOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Settings persistence needs a connection string (ConnectionStrings:DeviceCloud).");

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISettingsReloadHook, NoSettingsReloadHook>();
        services.AddDbContext<SettingsDbContext>((sp, o) =>
        {
            o.UseNpgsql(options.ConnectionString, n => n.MigrationsHistoryTable(SettingsDbContext.MigrationsHistoryTable, SettingsDbContext.Schema));
            var interceptors = sp.GetServices<IInterceptor>().ToArray();
            if (interceptors.Length > 0) o.AddInterceptors(interceptors);
        });
        services.AddScoped<ISettingRepository, SettingRepository>();
        services.AddScoped<ISettingsEditLock, SettingsEditLock>();
        services.AddScoped<ISettingsUnitOfWork, SettingsUnitOfWork>();
        services.AddSingleton<SettingCatalog>();
        services.AddSingleton<SettingsSnapshotStore>();
        services.AddSingleton<ISettingsSnapshotStore>(p => p.GetRequiredService<SettingsSnapshotStore>());
        services.AddSingleton<ISettingsReader>(p => p.GetRequiredService<SettingsSnapshotStore>());
        services.AddSingleton<ISettingsConfigurationSource, ConfigurationSettingsSource>();
        services.AddSingleton<SettingsMigrator>();
        services.AddScoped<SeedSettings>();
        services.AddScoped<SettingsAccess>();
        services.AddScoped<SettingEditor>();
        services.AddScoped<ListSettings>();
        services.AddScoped<UpdateSetting>();
        services.AddScoped<ResetSetting>();
        services.AddScoped<ISettingsEventPublisher, InProcessSettingsEventPublisher>();
        return services;
    }
}
