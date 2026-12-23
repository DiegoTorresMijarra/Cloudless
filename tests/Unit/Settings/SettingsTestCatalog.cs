using DeviceCloud.Settings.Application;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;
using DeviceCloud.Settings.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace DeviceCloud.Unit.Tests.Settings;

/// <summary>Test catalog of issue 0136: a lone limit and two settings bound by the rule Patch ≤ File.</summary>
internal sealed class TestCatalog : ISettingCatalogContribution
{
    public const string Limit = "Test:Limit";
    public const string Patch = "Test:Patch";
    public const string File = "Test:File";

    public IReadOnlyList<SettingDefinition> Definitions { get; } =
    [
        Integer(Limit, "10", "1", "100"),
        Integer(Patch, "10", "1", "1000"),
        Integer(File, "100", "1", "1000"),
    ];

    public static SettingDefinition Integer(string key, string @default, string min, string max) =>
        new(key, "Test", SettingKind.Integer, @default, min, max, Nullable: false, Fields: []);
}

internal sealed class PatchNotAboveFile : ISettingRuleContribution
{
    public const string Name = "Test:PatchNotAboveFile";

    public IReadOnlyList<SettingRuleViolation> Check(ISettingsSnapshot snapshot) =>
        long.Parse(snapshot.GetJson(TestCatalog.Patch)) <= long.Parse(snapshot.GetJson(TestCatalog.File))
            ? []
            : [new(Name, "El parche no puede superar al fichero.", [TestCatalog.Patch, TestCatalog.File])];
}

internal sealed class FakeSettingRepository : ISettingRepository
{
    public Dictionary<string, SettingRecord> Rows { get; } = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<SettingRecord>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<SettingRecord>>([.. Rows.Values]);

    public Task<SettingRecord?> GetAsync(string key, CancellationToken ct) => Task.FromResult(Rows.GetValueOrDefault(key));

    public Task<bool> InsertIfMissingAsync(SettingRecord record, CancellationToken ct) => Task.FromResult(Rows.TryAdd(record.Key, record));

    public Task<bool> UpdateIfVersionAsync(SettingRecord record, int expectedVersion, CancellationToken ct)
    {
        if (!Rows.TryGetValue(record.Key, out var current) || current.Version != expectedVersion)
            return Task.FromResult(false);
        Rows[record.Key] = record;
        return Task.FromResult(true);
    }

    public void Store(string key, string json, SettingSource source, int version = 1) =>
        Rows[key] = new SettingRecord(key, json, source, source == SettingSource.Environment ? json : null, DateTimeOffset.UnixEpoch, null, version);
}

internal sealed class FakeEditLock : ISettingsEditLock
{
    public Task<IAsyncDisposable> AcquireAsync(CancellationToken ct) => Task.FromResult<IAsyncDisposable>(new Released());

    private sealed class Released : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class PassThroughUnitOfWork : ISettingsUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
}

/// <summary>Real catalog, configuration source and snapshot store over an in-memory table.</summary>
internal sealed class SettingsWorld
{
    public SettingCatalog Catalog { get; } = new([new TestCatalog()], [new PatchNotAboveFile()]);
    public FakeSettingRepository Repository { get; } = new();
    public SettingsSnapshotStore Snapshot { get; }

    public SettingsWorld() => Snapshot = new SettingsSnapshotStore(Catalog, new NoSettingsReloadHook());

    public Task<SeedReport> SeedAsync(params (string Key, string Value)[] configuration)
    {
        var source = new ConfigurationSettingsSource(new ConfigurationBuilder()
            .AddInMemoryCollection(configuration.Select(c => KeyValuePair.Create(c.Key, (string?)c.Value))).Build());
        return new SeedSettings(Catalog, Repository, new FakeEditLock(), source, new PassThroughUnitOfWork(), Snapshot, TimeProvider.System)
            .RunAsync(CancellationToken.None);
    }
}
