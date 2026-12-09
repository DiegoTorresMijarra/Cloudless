using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Jobs.Maintenance;
using DeviceCloud.Unit.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DeviceCloud.Unit.Tests.Audit;

/// <summary>Issue 0098: the retention pass, its settings and its periodic job (fake clock, no wall time).</summary>
public class PurgeExpiredAuditTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    private sealed class InMemoryMaintenance(params DateTimeOffset[] lastAts) : IAuditMaintenance
    {
        public List<DateTimeOffset> Rows { get; } = [.. lastAts];
        public List<(DateTimeOffset Cutoff, int Batch)> Calls { get; } = [];

        public Task<int> DeleteExpiredBatchAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct)
        {
            Calls.Add((cutoff, batchSize));
            var expired = Rows.Where(r => r < cutoff).Take(batchSize).ToList();
            foreach (var row in expired) Rows.Remove(row);
            return Task.FromResult(expired.Count);
        }
    }

    private static PurgeExpiredAudit Sut(InMemoryMaintenance maintenance, FakeAuditLog log, int days = 30, int batch = 5000) =>
        new(maintenance, log, new AuditRetentionSettings(days, TimeSpan.FromHours(24)), new FakeTimeProvider(Now)) { BatchSize = batch };

    [Fact]
    public async Task It_deletes_what_is_older_than_the_retention_and_records_the_count()
    {
        var maintenance = new InMemoryMaintenance(Now.AddDays(-40), Now.AddDays(-10), Now.AddDays(-31));
        var log = new FakeAuditLog();

        var deleted = await Sut(maintenance, log).RunAsync(CancellationToken.None);

        Assert.Equal(2, deleted);
        Assert.Equal([Now.AddDays(-10)], maintenance.Rows);
        var record = Assert.Single(log.Records);
        Assert.Equal(AuditAuditActions.RetentionApplied, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.System, record.Principal);
        Assert.Equal("2", record.Details["deleted"]);
        Assert.Equal("30", record.Details["retentionDays"]);
        Assert.Equal(Now, record.At);
        Assert.All(maintenance.Calls, c => Assert.Equal(Now.AddDays(-30), c.Cutoff));
    }

    [Fact]
    public async Task It_keeps_asking_while_batches_come_back_full()
    {
        var maintenance = new InMemoryMaintenance(Enumerable.Range(0, 25).Select(i => Now.AddDays(-100 - i)).ToArray());
        var log = new FakeAuditLog();

        var deleted = await Sut(maintenance, log, batch: 10).RunAsync(CancellationToken.None);

        Assert.Equal(25, deleted);
        Assert.Empty(maintenance.Rows);
        Assert.Equal(3, maintenance.Calls.Count);
        Assert.Equal("25", Assert.Single(log.Records).Details["deleted"]);
    }

    [Fact]
    public async Task It_stops_after_an_exact_multiple_with_one_empty_batch()
    {
        var maintenance = new InMemoryMaintenance(Enumerable.Range(0, 20).Select(i => Now.AddDays(-100 - i)).ToArray());

        var deleted = await Sut(maintenance, new FakeAuditLog(), batch: 10).RunAsync(CancellationToken.None);

        Assert.Equal(20, deleted);
        Assert.Equal(3, maintenance.Calls.Count);
    }

    [Fact]
    public async Task It_records_nothing_when_nothing_expired()
    {
        var log = new FakeAuditLog();

        var deleted = await Sut(new InMemoryMaintenance(Now.AddDays(-1)), log).RunAsync(CancellationToken.None);

        Assert.Equal(0, deleted);
        Assert.Empty(log.Records);
    }

    [Fact]
    public void The_defaults_are_the_documented_ones()
    {
        Assert.Equal(365, AuditRetentionSettings.Default.RetentionDays);
        Assert.Equal(TimeSpan.FromHours(24), AuditRetentionSettings.Default.RetentionInterval);
        Assert.Empty(AuditRetentionSettings.Default.Validate());
    }

    [Theory]
    [InlineData(29)]
    [InlineData(5)]
    [InlineData(3651)]
    public void Retention_days_out_of_range_name_the_setting(int days)
    {
        var errors = new AuditRetentionSettings(days, TimeSpan.FromHours(24)).Validate();

        Assert.Contains("Audit:RetentionDays", Assert.Single(errors));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(3650)]
    public void Retention_days_on_the_limits_are_valid(int days) =>
        Assert.Empty(new AuditRetentionSettings(days, TimeSpan.FromHours(24)).Validate());

    [Theory]
    [InlineData("00:59:59")]
    [InlineData("7.00:00:01")]
    public void Retention_interval_out_of_range_names_the_setting(string interval)
    {
        var errors = new AuditRetentionSettings(365, TimeSpan.Parse(interval, System.Globalization.CultureInfo.InvariantCulture)).Validate();

        Assert.Contains("Audit:Maintenance:RetentionInterval", Assert.Single(errors));
    }

    [Fact]
    public void Retention_interval_limits_are_valid()
    {
        Assert.Empty(new AuditRetentionSettings(365, TimeSpan.FromHours(1)).Validate());
        Assert.Empty(new AuditRetentionSettings(365, TimeSpan.FromDays(7)).Validate());
    }

    private sealed class JobSut(IServiceScopeFactory scopes, TimeSpan interval, FakeTimeProvider time, CancellationTokenSource stop, int passes)
        : PurgeExpiredAuditJobService(scopes, new PurgeExpiredAuditSchedule(new AuditRetentionSettings(365, interval)), time, NullLogger<PurgeExpiredAuditJobService>.Instance)
    {
        public List<TimeSpan> Waits { get; } = [];

        protected override Task WaitAsync(TimeSpan delay, CancellationToken ct)
        {
            Waits.Add(delay);
            if (Waits.Count > passes)
                stop.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task RunAsync(CancellationToken ct) => ExecuteAsync(ct);
    }

    [Fact]
    public async Task The_job_waits_the_startup_delay_then_purges_once_per_interval()
    {
        var maintenance = new InMemoryMaintenance(Now.AddDays(-400));
        var services = new ServiceCollection();
        services.AddScoped(_ => Sut(maintenance, new FakeAuditLog(), days: 365));
        using var provider = services.BuildServiceProvider();
        using var stop = new CancellationTokenSource();
        var sut = new JobSut(provider.GetRequiredService<IServiceScopeFactory>(), TimeSpan.FromHours(6), new FakeTimeProvider(Now), stop, passes: 2);

        await sut.RunAsync(stop.Token);

        Assert.Equal([PurgeExpiredAuditJobService.StartupDelay, TimeSpan.FromHours(6), TimeSpan.FromHours(6)], sut.Waits);
        Assert.Empty(maintenance.Rows);
    }

    [Fact]
    public async Task A_failed_pass_returns_null_and_does_not_throw()
    {
        var services = new ServiceCollection();
        services.AddScoped<PurgeExpiredAudit>(_ => throw new InvalidOperationException("boom"));
        using var provider = services.BuildServiceProvider();
        using var stop = new CancellationTokenSource();
        var sut = new JobSut(provider.GetRequiredService<IServiceScopeFactory>(), TimeSpan.FromDays(1), new FakeTimeProvider(Now), stop, passes: 1);

        Assert.Null(await sut.RunOnceAsync(CancellationToken.None));
    }
}
