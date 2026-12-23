using DeviceCloud.Audit.Contracts;
using DeviceCloud.Contract.Tests.Support;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Health;
using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Ingest;

/// <summary>Issue 0150 (ingest.md 12.11): composition of the Ingest health panel and who may read it.</summary>
public sealed class GetIngestHealthTests
{
    private const long Mb = 1024L * 1024;
    private const long Gb = 1024L * Mb;
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private sealed class Staging(StagingCapacity capacity) : InMemoryUploadStagingStore
    {
        public override Task<StagingCapacity> GetCapacityAsync(CancellationToken ct) => Task.FromResult(capacity);
    }

    private sealed class World
    {
        public FakeAuditLog Audit { get; } = new();
        public long FreeBytes { get; set; } = 100 * Gb;
        public long Committed { get; set; } = 300 * Mb;
        public List<IngestMaintenanceRecord> Runs { get; } = [];

        public Task<IngestHealthResult> ExecuteAsync(CurrentPrincipal principal)
        {
            var (uploads, u) = Fake<IUploadRepository>.Create();
            u.Members[nameof(IUploadRepository.SumOutstandingStagingBytesAsync)] = _ => Committed;
            u.Members[nameof(IUploadRepository.CountOpenByKindAsync)] = _ => new OpenUploadCounts(3, 2);
            var (runs, r) = Fake<IIngestMaintenanceRuns>.Create();
            r.Members[nameof(IIngestMaintenanceRuns.ListLatestAsync)] = _ => (IReadOnlyList<IngestMaintenanceRecord>)Runs;
            var (settings, s) = Fake<IIngestSettings>.Create();
            s.Members["get_Current"] = _ => new IngestSettingsSnapshot();
            return new GetIngestHealth(new Staging(new StagingCapacity(500 * Gb, FreeBytes)), uploads, runs, settings, Audit, new FakeClock(Now))
                .ExecuteAsync(principal, "192.0.2.1", default);
        }
    }

    private static CurrentPrincipal Principal(GlobalRole role, SessionKind kind = SessionKind.Pwa)
    {
        var id = Guid.NewGuid();
        return new CurrentPrincipal(PrincipalType.User, id, id, role, null, Guid.NewGuid(), kind);
    }

    private static readonly CurrentPrincipal Root = Principal(GlobalRole.Superadmin);

    [Fact]
    public async Task The_staging_reports_capacity_committed_bytes_the_margin_and_the_open_uploads()
    {
        var view = (await new World().ExecuteAsync(Root)).Value!;

        Assert.Equal(new StagingHealth(500 * Gb, 100 * Gb, 300 * Mb, 5 * Gb, false), view.Staging);
        Assert.Equal(new OpenUploadCounts(3, 2), view.OpenUploads);
    }

    [Theory]
    [InlineData(10 * Gb + 300 * Mb, false)]
    [InlineData(10 * Gb + 300 * Mb - 1, true)]
    public async Task It_warns_when_the_free_space_not_committed_is_below_twice_the_margin(long free, bool warn)
    {
        var view = (await new World { FreeBytes = free }.ExecuteAsync(Root)).Value!;

        Assert.Equal((free, warn), (view.Staging.FreeBytes, view.Staging.Warn));
    }

    [Fact]
    public async Task Both_maintenance_jobs_are_listed_with_their_last_run()
    {
        var w = new World();
        w.Runs.Add(new IngestMaintenanceRecord(IngestMaintenanceKind.ExpireUploads, Now.AddHours(-1), Now.AddHours(-1).AddSeconds(2), "Succeeded"));

        var view = (await w.ExecuteAsync(Root)).Value!;

        Assert.Equal(["expire-uploads", "clean-staging"], view.Maintenance.Select(m => m.Kind));
        Assert.Equal(new IngestLastRun(Now.AddHours(-1), Now.AddHours(-1).AddSeconds(2), "Succeeded"), view.Maintenance[0].LastRun);
        Assert.False(view.Maintenance[0].Running);
        Assert.Null(view.Maintenance[1].LastRun);
    }

    [Fact]
    public async Task An_unfinished_run_counts_as_running()
    {
        var w = new World();
        w.Runs.Add(new IngestMaintenanceRecord(IngestMaintenanceKind.CleanStaging, Now, null, "Running"));

        var view = (await w.ExecuteAsync(Root)).Value!;

        Assert.True(Assert.Single(view.Maintenance, m => m.Kind == "clean-staging").Running);
    }

    [Theory]
    [InlineData(GlobalRole.Admin, SessionKind.Pwa, "superadmin_required")]
    [InlineData(GlobalRole.Superadmin, SessionKind.OAuthClient, "interactive_session_required")]
    public async Task Only_a_superadmin_in_the_PWA_reads_it_and_the_refusal_is_audited(GlobalRole role, SessionKind kind, string code)
    {
        var w = new World();

        var result = await w.ExecuteAsync(Principal(role, kind));

        Assert.Equal((null, code), (result.Value, result.Code));
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal("ingest.access.denied", record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal("health.get", record.Details["operation"]);
        Assert.Equal(code, record.Details["reason"]);
    }
}
