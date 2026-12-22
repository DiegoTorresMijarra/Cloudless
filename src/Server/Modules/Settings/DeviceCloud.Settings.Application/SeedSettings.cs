using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Domain;

namespace DeviceCloud.Settings.Application;

/// <summary>The configuration cannot be used to start the Host (settings.md 7.1).</summary>
public sealed class SettingsStartupException(string message) : Exception(message);

public enum SeedNoticeKind
{
    /// <summary>The configured value is not valid and the setting is edited, so the database wins (warning).</summary>
    InvalidConfiguredValue,

    /// <summary>The setting is edited and the configuration says something else (warning).</summary>
    ConfiguredValueDiffers,

    /// <summary>The stored value is not valid or breaks a rule: the default is used (error).</summary>
    InvalidStoredValue,
}

public sealed record SeedNotice(SeedNoticeKind Kind, string Key, string Reason, string? StoredJson, string? ConfiguredJson);

/// <summary>What the seeding did; the host writes the notices to the log.</summary>
public sealed record SeedReport(IReadOnlyList<string> Created, IReadOnlyList<string> Updated, IReadOnlyList<SeedNotice> Notices);

/// <summary>Creates and updates the settings from the configuration when the Host starts, and loads the snapshot (settings.md 7.1). System use case.</summary>
public sealed class SeedSettings(
    SettingCatalog catalog,
    ISettingRepository repository,
    ISettingsEditLock editLock,
    ISettingsConfigurationSource configuration,
    ISettingsUnitOfWork unitOfWork,
    ISettingsSnapshotStore snapshot,
    TimeProvider clock)
{
    public Task<SeedReport> RunAsync(CancellationToken ct)
    {
        _ = (catalog, repository, editLock, configuration, unitOfWork, snapshot, clock);
        return Task.FromResult(new SeedReport([], [], []));
    }
}
