using DeviceCloud.Settings.Application;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;

namespace DeviceCloud.Settings.Infrastructure;

/// <summary>Test seam: called with the rows just read, before they replace the snapshot, so a test can delay a reload.</summary>
public interface ISettingsReloadHook
{
    Task BeforeApplyAsync(IReadOnlyList<SettingRecord> records, CancellationToken ct);
}

public sealed class NoSettingsReloadHook : ISettingsReloadHook
{
    public Task BeforeApplyAsync(IReadOnlyList<SettingRecord> records, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Singleton snapshot of the business settings.</summary>
public sealed class SettingsSnapshotStore(SettingCatalog catalog, ISettingsReloadHook hook) : ISettingsSnapshotStore
{
    public ISettingsSnapshot Current { get; } = new Empty();

    public Task ApplyAsync(IReadOnlyList<SettingRecord> records, CancellationToken ct)
    {
        _ = (catalog, hook);
        return Task.CompletedTask;
    }

    private sealed class Empty : ISettingsSnapshot
    {
        public long Revision => 0;

        public string GetJson(string key) => "null";
    }
}
