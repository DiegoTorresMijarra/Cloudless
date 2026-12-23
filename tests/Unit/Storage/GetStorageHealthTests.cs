using DeviceCloud.Storage.Infrastructure.Settings;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Health;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Infrastructure;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0150 (storage.md 12.7): composition of the Storage health panel and who may read it.</summary>
public sealed class GetStorageHealthTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private sealed class Probe(StorageCapacity? capacity) : IBlobStoreCapacityProbe
    {
        public Task<StorageCapacity?> GetAsync(CancellationToken ct) => Task.FromResult(capacity);
    }

    private sealed class World
    {
        public FakeMaintenanceRuns Runs { get; } = new([]);
        public GcFakeBlobIndex Index { get; } = new();
        public FakeAuditLog Audit { get; } = new();
        public StorageSettingsSnapshot Settings { get; set; } = new();
        public StorageCapacity? Capacity { get; set; } = new(1000, 600);

        public Task<StorageHealthView> ExecuteAsync(CurrentPrincipal principal) => new GetStorageHealth(
            new FixedStorageSettings(Settings), new Probe(Capacity), Runs, new FakeThumbnailRepository(Index), Audit, new FakeClock(Now))
            .ExecuteAsync(principal, "192.0.2.1", default);

        public async Task RunAsync(MaintenanceKind kind, DateTimeOffset startedAt, MaintenanceStatus? end)
        {
            var run = await Runs.StartAsync(kind, startedAt, default);
            if (end is { } status)
                await Runs.CompleteAsync(run.Id, status, new Dictionary<string, long>(), null, startedAt.AddMinutes(1), default);
        }
    }

    private static CurrentPrincipal Principal(GlobalRole role, SessionKind kind = SessionKind.Pwa)
    {
        var id = Guid.NewGuid();
        return new CurrentPrincipal(PrincipalType.User, id, id, role, null, Guid.NewGuid(), kind);
    }

    private static readonly CurrentPrincipal Root = Principal(GlobalRole.Superadmin);

    [Fact]
    public async Task The_BlobStore_reports_its_provider_and_capacity()
    {
        var view = await new World().ExecuteAsync(Root);

        Assert.Equal("FileSystem", view.BlobStore.Provider);
        Assert.Equal(1000, view.BlobStore.TotalBytes);
        Assert.Equal(600, view.BlobStore.FreeBytes);
        Assert.False(view.BlobStore.Warn);
    }

    [Fact]
    public async Task A_provider_without_capacity_reports_no_bytes_and_no_warning()
    {
        var w = new World { Capacity = null, Settings = new() { BlobStore = new() { Provider = BlobStoreProvider.S3 } } };

        var view = await w.ExecuteAsync(Root);

        Assert.Equal("S3", view.BlobStore.Provider);
        Assert.Null(view.BlobStore.TotalBytes);
        Assert.Null(view.BlobStore.FreeBytes);
        Assert.False(view.BlobStore.Warn);
    }

    [Theory]
    [InlineData(10, 50, true)]
    [InlineData(10, 100, false)]
    [InlineData(50, 499, true)]
    public async Task It_warns_below_the_configured_percentage_of_free_space(int percent, long free, bool warn)
    {
        var w = new World { Capacity = new(1000, free), Settings = new() { Health = new() { FreeSpaceWarnPercent = percent } } };

        Assert.Equal(warn, (await w.ExecuteAsync(Root)).BlobStore.Warn);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(50, true)]
    [InlineData(51, false)]
    public void The_free_space_warning_percentage_is_validated_by_range(int percent, bool valid)
    {
        var errors = StorageSettingsValidator.Validate(new StorageSettingsSnapshot { Health = new() { FreeSpaceWarnPercent = percent } });

        Assert.Equal(valid ? 0 : 1, errors.Count(e => e.Contains("Storage:Health:FreeSpaceWarnPercent", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_free_space_warning_percentage_is_read_from_configuration()
    {
        var options = new StorageOptions { Health = new() { FreeSpaceWarnPercent = 20 } };

        Assert.Equal(20, options.ToSnapshot().Health.FreeSpaceWarnPercent);
        Assert.True(new StorageOptionsValidator().Validate(null, new StorageOptions { Health = new() { FreeSpaceWarnPercent = 51 } }).Failed);
    }

    [Fact]
    public async Task Every_maintenance_job_is_listed_with_its_last_run()
    {
        var w = new World();
        await w.RunAsync(MaintenanceKind.Retention, Now.AddDays(-2), MaintenanceStatus.Succeeded);
        await w.RunAsync(MaintenanceKind.Retention, Now.AddDays(-1), MaintenanceStatus.Failed);
        await w.RunAsync(MaintenanceKind.BlobGc, Now.AddMinutes(-5), null);

        var view = await w.ExecuteAsync(Root);

        Assert.Equal(Enum.GetValues<MaintenanceKind>().Length, view.Maintenance.Count);
        var retention = view.Maintenance.Single(m => m.Kind == "retention");
        Assert.Equal(Now.AddDays(-1), retention.LastRun!.StartedAt);
        Assert.Equal(Now.AddDays(-1).AddMinutes(1), retention.LastRun.FinishedAt);
        Assert.Equal("Failed", retention.LastRun.Status);
        Assert.False(retention.Running);
        var gc = view.Maintenance.Single(m => m.Kind == "gc");
        Assert.True(gc.Running);
        Assert.Null(gc.LastRun!.FinishedAt);
        Assert.Null(view.Maintenance.Single(m => m.Kind == "usage").LastRun);
    }

    [Fact]
    public async Task The_thumbnail_backlog_counts_pending_and_failed()
    {
        var w = new World();
        var statuses = new[] { ThumbnailStatus.Pending, ThumbnailStatus.Processing, ThumbnailStatus.Failed, ThumbnailStatus.Ready };
        for (var i = 0; i < statuses.Length; i++)
        {
            var hash = new BlobHash(new string((char)('a' + i), 64));
            w.Index.Tasks[hash] = new ThumbnailTask(hash, statuses[i], 0, null, null, null, Now, Now);
        }

        var view = await w.ExecuteAsync(Root);

        Assert.Equal(2, view.Thumbnails.Pending);
        Assert.Equal(1, view.Thumbnails.Failed);
    }

    [Theory]
    [InlineData(GlobalRole.Admin, SessionKind.Pwa, "superadmin_required")]
    [InlineData(GlobalRole.User, SessionKind.Pwa, "superadmin_required")]
    [InlineData(GlobalRole.Superadmin, SessionKind.OAuthClient, "interactive_session_required")]
    public async Task Only_a_superadmin_in_the_PWA_reads_it_and_the_refusal_is_audited(GlobalRole role, SessionKind kind, string code)
    {
        var w = new World();
        var principal = Principal(role, kind);

        var error = await Assert.ThrowsAsync<SpaceException>(() => w.ExecuteAsync(principal));

        Assert.Equal(code, error.Code);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal("storage.access.denied", record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal("health.get", record.Details["operation"]);
        Assert.Equal(code, record.Details["error"]);
    }

    [Fact]
    public async Task Reading_the_panel_is_not_audited()
    {
        var w = new World();

        var view = await w.ExecuteAsync(Root);

        Assert.NotEmpty(view.Maintenance);
        Assert.Empty(w.Audit.Records);
    }
}
