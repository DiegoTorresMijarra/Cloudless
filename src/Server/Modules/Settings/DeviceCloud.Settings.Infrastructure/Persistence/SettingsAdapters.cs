using DeviceCloud.Settings.Application.Ports;

namespace DeviceCloud.Settings.Infrastructure.Persistence;

public sealed class SettingRepository(SettingsDbContext db) : ISettingRepository
{
    public Task<IReadOnlyList<SettingRecord>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<SettingRecord>>(db is null ? null! : []);

    public Task<SettingRecord?> GetAsync(string key, CancellationToken ct) => Task.FromResult<SettingRecord?>(null);

    public Task<bool> InsertIfMissingAsync(SettingRecord record, CancellationToken ct) => Task.FromResult(false);

    public Task<bool> UpdateIfVersionAsync(SettingRecord record, int expectedVersion, CancellationToken ct) => Task.FromResult(false);
}

public sealed class SettingsEditLock(SettingsDbContext db) : ISettingsEditLock
{
    public Task<IAsyncDisposable> AcquireAsync(CancellationToken ct) => Task.FromResult<IAsyncDisposable>(db is null ? null! : new Released());

    private sealed class Released : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class SettingsUnitOfWork(SettingsDbContext db) : ISettingsUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => db is null ? default! : work(ct);
}
