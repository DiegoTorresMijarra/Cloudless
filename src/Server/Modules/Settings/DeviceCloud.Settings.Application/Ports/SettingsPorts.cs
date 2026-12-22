using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;

namespace DeviceCloud.Settings.Application.Ports;

/// <summary>The stored row of a setting (settings.md 3).</summary>
public sealed record SettingRecord(
    string Key,
    string ValueJson,
    SettingSource Source,
    string? SeededValueJson,
    DateTimeOffset UpdatedAt,
    Guid? UpdatedByUserId,
    int Version);

public interface ISettingRepository
{
    Task<IReadOnlyList<SettingRecord>> ListAsync(CancellationToken ct);

    Task<SettingRecord?> GetAsync(string key, CancellationToken ct);

    /// <summary>False if the key already has a row.</summary>
    Task<bool> InsertIfMissingAsync(SettingRecord record, CancellationToken ct);

    /// <summary>False if the row is no longer at <paramref name="expectedVersion"/>.</summary>
    Task<bool> UpdateIfVersionAsync(SettingRecord record, int expectedVersion, CancellationToken ct);
}

/// <summary>Serializes every change of settings; taken inside the unit of work and released when its transaction ends.</summary>
public interface ISettingsEditLock
{
    Task<IAsyncDisposable> AcquireAsync(CancellationToken ct);
}

/// <summary>The value the configuration has for a setting, as JSON of its kind; null if there is none. It is not validated.</summary>
public interface ISettingsConfigurationSource
{
    string? GetConfiguredJson(SettingDefinition definition);
}

public interface ISettingsUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct);
}

public interface ISettingsEventPublisher
{
    Task PublishAsync(ISettingsEvent @event, CancellationToken ct);
}

/// <summary>Write side of the in-memory snapshot behind <see cref="ISettingsReader"/>.</summary>
public interface ISettingsSnapshotStore : ISettingsReader
{
    /// <summary>Takes the rows read after a commit. Monotone: a row only replaces the one in memory if its Version is greater.</summary>
    Task ApplyAsync(IReadOnlyList<SettingRecord> records, CancellationToken ct);
}
