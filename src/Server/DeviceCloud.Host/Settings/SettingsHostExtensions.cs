using DeviceCloud.Settings.Application;
using DeviceCloud.Settings.Infrastructure;

namespace DeviceCloud.Host.Settings;

public static class SettingsHostExtensions
{
    public const string ConnectionStringName = "DeviceCloud";
    public const string ApplyMigrationsKey = "Settings:ApplyMigrationsOnStartup";

    /// <summary>
    /// Business settings (ADR-0029, issue 0136). With <c>ConnectionStrings:DeviceCloud</c> it registers the persistence, applies the
    /// migrations (unless <c>Settings:ApplyMigrationsOnStartup</c> is false) and seeds the settings from the configuration before serving.
    /// </summary>
    public static WebApplicationBuilder AddSettingsModule(this WebApplicationBuilder builder)
    {
        var connectionString = builder.Configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            return builder;

        var applyMigrations = builder.Configuration.GetValue(ApplyMigrationsKey, true);
        builder.Services.AddSettingsPersistence(o =>
        {
            o.ConnectionString = connectionString;
            o.ApplyMigrationsOnStartup = applyMigrations;
        });
        builder.Services.AddHostedService<SettingsStartupHostedService>();
        return builder;
    }
}

/// <summary>Migrates and seeds before the Host starts serving; a failure aborts the startup.</summary>
internal sealed partial class SettingsStartupHostedService(
    SettingsMigrator migrator,
    SettingsPersistenceOptions options,
    IServiceScopeFactory scopes,
    ILogger<SettingsStartupHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.ApplyMigrationsOnStartup)
            await migrator.MigrateAsync(cancellationToken);
        await using var scope = scopes.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<SeedSettings>().RunAsync(cancellationToken);
        foreach (var notice in report.Notices)
        {
            switch (notice.Kind)
            {
                case SeedNoticeKind.InvalidConfiguredValue:
                    LogInvalidConfiguredValue(logger, notice.Key, notice.ConfiguredJson, notice.Reason, notice.StoredJson);
                    break;
                case SeedNoticeKind.ConfiguredValueDiffers:
                    LogConfiguredValueDiffers(logger, notice.Key, notice.StoredJson, notice.ConfiguredJson);
                    break;
                default:
                    LogInvalidStoredValue(logger, notice.Key, notice.StoredJson, notice.Reason);
                    break;
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(LogLevel.Warning,
        "Setting {Key} was edited: the configured value {ConfiguredValue} is not valid ({Reason}) and the stored value {StoredValue} is used.")]
    private static partial void LogInvalidConfiguredValue(ILogger logger, string key, string? configuredValue, string reason, string? storedValue);

    [LoggerMessage(LogLevel.Warning,
        "Setting {Key} was edited: the stored value {StoredValue} is used instead of the configured value {ConfiguredValue}.")]
    private static partial void LogConfiguredValueDiffers(ILogger logger, string key, string? storedValue, string? configuredValue);

    [LoggerMessage(LogLevel.Error, "Setting {Key}: the stored value {StoredValue} is not valid and the default is used ({Reason}).")]
    private static partial void LogInvalidStoredValue(ILogger logger, string key, string? storedValue, string reason);
}
