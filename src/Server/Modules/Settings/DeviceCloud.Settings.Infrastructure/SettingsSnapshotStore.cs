using System.Collections.Immutable;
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

/// <summary>Singleton snapshot of the business settings. Until the seeding it holds the defaults, with Revision 0.</summary>
public sealed class SettingsSnapshotStore(SettingCatalog catalog, ISettingsReloadHook hook) : ISettingsSnapshotStore
{
    private Snapshot _current = new(catalog, ImmutableDictionary.Create<string, SettingRecord>(StringComparer.Ordinal), 0);

    public ISettingsSnapshot Current => Volatile.Read(ref _current);

    public async Task ApplyAsync(IReadOnlyList<SettingRecord> records, CancellationToken ct)
    {
        await hook.BeforeApplyAsync(records, ct);
        while (true)
        {
            var seen = Volatile.Read(ref _current);
            var merged = seen.Records;
            foreach (var record in records)
            {
                if (!merged.TryGetValue(record.Key, out var held) || record.Version > held.Version)
                    merged = merged.SetItem(record.Key, record);
            }

            // The first load always counts (Revision 1); later ones only if a row is newer than the one held.
            if (seen.Revision > 0 && ReferenceEquals(merged, seen.Records))
                return;
            var next = new Snapshot(catalog, merged, seen.Revision + 1);
            if (ReferenceEquals(Interlocked.CompareExchange(ref _current, next, seen), seen))
                return;
        }
    }

    private sealed class Snapshot(SettingCatalog catalog, ImmutableDictionary<string, SettingRecord> records, long revision) : ISettingsSnapshot
    {
        private readonly IReadOnlyDictionary<string, string> _values = SettingsEvaluation.Evaluate(catalog, records).Values;

        public ImmutableDictionary<string, SettingRecord> Records => records;

        public long Revision => revision;

        public string GetJson(string key) =>
            _values.TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"{key} is not a business setting.");
    }
}
