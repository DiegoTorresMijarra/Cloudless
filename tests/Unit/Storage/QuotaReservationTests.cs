using CsCheck;
using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Domain of the quota reservations (issue 0100, storage.md 2.7).</summary>
public class QuotaReservationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly ReservationHolder Holder = new(ReservationHolderKind.BackupRun, Guid.NewGuid());

    private static QuotaReservation Reservation(long bytes = 100, long? remaining = null, ReservationState state = ReservationState.Active) =>
        new(QuotaReservationId.New(), Holder, SpaceId.New(), new UserId(Guid.NewGuid()), bytes, remaining ?? bytes, state, Now, Now.AddHours(1),
            state == ReservationState.Released ? Now : null, state == ReservationState.Released ? ReservationReleaseReason.Completed : null);

    // Escenario: reglas del dominio de la reserva
    [Theory]
    [InlineData(100, 30, 50, 30, 0)]
    [InlineData(100, 30, 30, 30, 0)]
    [InlineData(100, 30, 10, 10, 20)]
    [InlineData(100, 100, 0, 0, 100)]
    [InlineData(100, 0, 5, 0, 0)]
    public void Consuming_takes_at_most_what_remains_and_the_reservation_stays_active(long reserved, long remaining, long requested, long consumed, long left)
    {
        var reservation = Reservation(reserved, remaining);

        var outcome = reservation.TryConsume(requested, out var taken);

        Assert.Equal(ReservationOutcome.Applied, outcome);
        Assert.Equal(consumed, taken);
        Assert.Equal(left, reservation.RemainingBytes);
        Assert.Equal(ReservationState.Active, reservation.State);
        Assert.Equal(reserved, reservation.ReservedBytes);
    }

    // Escenario: error, consumir una reserva liberada
    [Fact]
    public void A_released_reservation_is_neither_consumed_nor_extended()
    {
        var reservation = Reservation(100, 0, ReservationState.Released);
        var expires = reservation.ExpiresAt;

        Assert.Equal(ReservationOutcome.NotActive, reservation.TryConsume(10, out var taken));
        Assert.Equal(0, taken);
        Assert.Equal(ReservationOutcome.NotActive, reservation.Extend(Now.AddDays(1)));
        Assert.Equal(expires, reservation.ExpiresAt);
        Assert.Equal(0, reservation.RemainingBytes);
    }

    [Fact]
    public void Releasing_returns_what_remained_marks_the_reason_and_is_idempotent()
    {
        var reservation = Reservation(100, 40);

        var first = reservation.Release(ReservationReleaseReason.Expired, Now.AddMinutes(5));
        var second = reservation.Release(ReservationReleaseReason.Completed, Now.AddMinutes(9));

        Assert.Equal(40, first);
        Assert.Equal(0, second);
        Assert.Equal(ReservationState.Released, reservation.State);
        Assert.Equal(0, reservation.RemainingBytes);
        Assert.Equal(ReservationReleaseReason.Expired, reservation.ReleaseReason);
        Assert.Equal(Now.AddMinutes(5), reservation.ReleasedAt);
    }

    [Fact]
    public void Extending_moves_the_expiry_forward_and_never_backwards()
    {
        var reservation = Reservation();

        Assert.Equal(ReservationOutcome.Applied, reservation.Extend(Now.AddHours(3)));
        Assert.Equal(Now.AddHours(3), reservation.ExpiresAt);
        Assert.Equal(ReservationOutcome.Applied, reservation.Extend(Now.AddHours(2)));
        Assert.Equal(Now.AddHours(3), reservation.ExpiresAt);
    }

    [Fact]
    public void A_new_reservation_is_active_with_everything_remaining()
    {
        var reservation = QuotaReservation.Create(Holder, SpaceId.New(), new UserId(Guid.NewGuid()), 70, Now, Now.AddHours(1));

        Assert.Equal(ReservationState.Active, reservation.State);
        Assert.Equal(70, reservation.RemainingBytes);
        Assert.Equal(70, reservation.ReservedBytes);
        Assert.Null(reservation.ReleasedAt);
        Assert.Null(reservation.ReleaseReason);
    }

    [Fact]
    public void Remaining_bytes_stay_between_zero_and_what_was_reserved()
    {
        Gen.Select(Gen.Long[0, 1000], Gen.Long[0, 1000].List[0, 6])
            .Sample((reserved, requests) =>
            {
                var reservation = Reservation(reserved);
                foreach (var request in requests)
                {
                    reservation.TryConsume(request, out var taken);
                    Assert.InRange(taken, 0, request);
                    Assert.InRange(reservation.RemainingBytes, 0, reserved);
                }
            }, iter: 200);
    }

    // Escenario: lo reservado cuenta en la admisión
    [Theory]
    [InlineData(60, 30, 15, false)]
    [InlineData(60, 30, 10, true)]
    [InlineData(60, 30, 11, false)]
    [InlineData(60, 0, 40, true)]
    public void The_admission_counts_what_is_reserved(long used, long reserved, long delta, bool fits)
    {
        var change = new UsageCounter(used, 100, null, reserved).Evaluate(delta);

        Assert.Equal(fits, change.Fits);
        Assert.Equal(fits ? used + delta : used, change.NewUsedBytes);
    }

    [Fact]
    public void Without_a_quota_everything_fits_whatever_is_reserved()
    {
        Assert.True(new UsageCounter(60, null, null, 1_000_000).Evaluate(500).Fits);
    }

    [Fact]
    public void A_release_never_fails_even_when_used_and_reserved_exceed_a_lowered_quota()
    {
        var change = new UsageCounter(90, 50, null, 30).Evaluate(-10);

        Assert.True(change.Fits);
        Assert.Equal(80, change.NewUsedBytes);
    }

    [Fact]
    public void The_thresholds_count_only_the_used_bytes()
    {
        // 70 used + 25 reserved is 95 % of the quota with the reservation, but the 80 % warning waits for the real usage.
        var change = new UsageCounter(70, 100, null, 25).Evaluate(5);

        Assert.True(change.Fits);
        Assert.Null(change.ThresholdReached);
        Assert.Null(change.NewWarnedThreshold);
        Assert.Equal(80, new UsageCounter(70, 100, null, 10).Evaluate(10).ThresholdReached);
    }

    // Propiedad: tras una admisión, UsedBytes + ReservedBytes nunca supera la cuota.
    [Fact]
    public void After_an_admission_used_plus_reserved_never_exceed_the_quota()
    {
        Gen.Select(Gen.Long[0, 1000], Gen.Long[0, 500], Gen.Long[0, 1000], Gen.Long[1, 600])
            .Where((used, reserved, quota, delta) => used + reserved <= quota)
            .Sample((used, reserved, quota, delta) =>
            {
                var change = new UsageCounter(used, quota, null, reserved).Evaluate(delta);
                Assert.True(change.NewUsedBytes + reserved <= quota, $"used {change.NewUsedBytes} + reserved {reserved} > quota {quota}");
                Assert.Equal(used + reserved + delta <= quota, change.Fits);
            }, iter: 500);
    }
}
