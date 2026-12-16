using DeviceCloud.Audit.Contracts;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Quota;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0102 (storage.md 6.15), application layer (ADR-0017): the expiry of quota reservations with fakes of every port.</summary>
public class ExpireQuotaReservationsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private const long Mb = 1024 * 1024;

    private readonly FakeQuotaReservations _reservations = new();
    private readonly FakeUsageCounters _counters = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly SpaceId _space = SpaceId.New();
    private readonly UserId _user = new(Guid.NewGuid());

    private ExpireQuotaReservations Sut()
    {
        var releaser = new QuotaReservationReleaser(_counters, _reservations, new FakeUnitOfWork(), _time);
        return new ExpireQuotaReservations(_reservations, releaser, _audit, _time);
    }

    private QuotaReservation Add(long bytes, TimeSpan expiresIn)
    {
        var r = QuotaReservation.Create(new ReservationHolder(ReservationHolderKind.BackupRun, Guid.NewGuid()), _space, _user, bytes, Now.AddHours(-2), Now + expiresIn);
        _reservations.Items[r.Id] = r;
        _counters.Reserved[UsageScope.ForSpace(_space)] = _counters.Reserved.GetValueOrDefault(UsageScope.ForSpace(_space)) + bytes;
        _counters.Reserved[UsageScope.ForUser(_user)] = _counters.Reserved.GetValueOrDefault(UsageScope.ForUser(_user)) + bytes;
        return r;
    }

    [Fact]
    public async Task An_expired_reservation_is_released_and_the_counters_drop()
    {
        var expired = Add(10 * Mb, -TimeSpan.FromMinutes(1));
        var live = Add(5 * Mb, TimeSpan.FromHours(1));

        var result = await Sut().ExecuteAsync(default);

        Assert.Equal(new ExpireQuotaReservationsResult(1, 10 * Mb, 0), result);
        Assert.Equal(ReservationReleaseReason.Expired, expired.ReleaseReason);
        Assert.True(live.IsActive);
        Assert.Equal(5 * Mb, _counters.Reserved[UsageScope.ForSpace(_space)]);
        Assert.Equal(5 * Mb, _counters.Reserved[UsageScope.ForUser(_user)]);
    }

    [Fact]
    public async Task One_aggregated_audit_is_written_per_pass()
    {
        Add(10 * Mb, -TimeSpan.FromMinutes(1));
        Add(4 * Mb, -TimeSpan.FromMinutes(5));

        await Sut().ExecuteAsync(default);

        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.QuotaReservationsExpired, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipalType.System, record.Principal.Type);
        Assert.Equal("2", record.Details["count"]);
        Assert.Equal((14 * Mb).ToString(System.Globalization.CultureInfo.InvariantCulture), record.Details["bytes"]);
    }

    [Fact]
    public async Task A_pass_with_nothing_due_changes_and_audits_nothing()
    {
        var live = Add(5 * Mb, TimeSpan.FromHours(1));

        var result = await Sut().ExecuteAsync(default);

        Assert.Equal(new ExpireQuotaReservationsResult(0, 0, 0), result);
        Assert.True(live.IsActive);
        Assert.Empty(_audit.Records);
        Assert.Equal(5 * Mb, _counters.Reserved[UsageScope.ForSpace(_space)]);
    }

    [Fact]
    public async Task A_reservation_extended_before_the_pass_is_not_released()
    {
        var r = Add(5 * Mb, -TimeSpan.FromMinutes(1));
        r.Extend(Now.AddHours(2));

        var result = await Sut().ExecuteAsync(default);

        Assert.Equal(0, result.Released);
        Assert.True(r.IsActive);
    }

    [Fact]
    public async Task A_reservation_extended_between_listing_and_lock_is_not_released_and_not_audited()
    {
        var r = Add(5 * Mb, -TimeSpan.FromMinutes(1));
        _reservations.OnLock = _ => r.Extend(Now.AddHours(2));

        var result = await Sut().ExecuteAsync(default);

        Assert.Equal(new ExpireQuotaReservationsResult(0, 0, 0), result);
        Assert.True(r.IsActive);
        Assert.Empty(_audit.Records);
        Assert.Equal(5 * Mb, _counters.Reserved[UsageScope.ForSpace(_space)]);
    }

    [Fact]
    public async Task A_failing_reservation_does_not_stop_the_pass_and_is_counted_as_failed()
    {
        var bad = Add(3 * Mb, -TimeSpan.FromMinutes(10));
        var good = Add(7 * Mb, -TimeSpan.FromMinutes(1));
        _reservations.OnLock = id => { if (id == bad.Id) throw new InvalidOperationException("boom"); };

        var result = await Sut().ExecuteAsync(default);

        Assert.Equal(new ExpireQuotaReservationsResult(1, 7 * Mb, 1), result);
        Assert.True(bad.IsActive);
        Assert.False(good.IsActive);
        Assert.Equal("1", Assert.Single(_audit.Records).Details["count"]);
    }

    [Fact]
    public async Task A_timeout_that_is_not_the_callers_cancellation_counts_as_a_failed_element()
    {
        var bad = Add(3 * Mb, -TimeSpan.FromMinutes(10));
        Add(7 * Mb, -TimeSpan.FromMinutes(1));
        _reservations.OnLock = id => { if (id == bad.Id) throw new OperationCanceledException("internal timeout"); };

        var result = await Sut().ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.Released);
    }

    [Fact]
    public async Task The_callers_cancellation_propagates()
    {
        Add(3 * Mb, -TimeSpan.FromMinutes(10));
        using var cts = new CancellationTokenSource();
        _reservations.OnLock = _ => { cts.Cancel(); cts.Token.ThrowIfCancellationRequested(); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sut().ExecuteAsync(cts.Token));
    }

    [Fact]
    public async Task The_job_reports_released_bytes_and_failures()
    {
        var bad = Add(3 * Mb, -TimeSpan.FromMinutes(10));
        Add(7 * Mb, -TimeSpan.FromMinutes(1));
        _reservations.OnLock = id => { if (id == bad.Id) throw new InvalidOperationException("boom"); };

        var result = await new QuotaReservationsMaintenanceJob(Sut()).RunAsync(default);

        Assert.Equal(1, result.Stats["released"]);
        Assert.Equal(7 * Mb, result.Stats["bytesFreed"]);
        Assert.Equal(1, result.Stats["failed"]);
        Assert.Equal("partial_failure", result.ErrorCode);
    }
}
