using CsCheck;
using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

public class QuotaTests
{
    private static readonly DateTimeOffset Day = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly PrincipalRef Pablo = PrincipalRef.ForUser(new UserId(Guid.NewGuid()));
    private static readonly PrincipalRef Lucia = PrincipalRef.ForUser(new UserId(Guid.NewGuid()));

    // Escenario: cuota excedida
    [Fact]
    public void Adding_more_than_what_is_left_does_not_fit_and_leaves_the_usage_unchanged()
    {
        var change = new UsageCounter(90, 100, null).Evaluate(20);

        Assert.False(change.Fits);
        Assert.Equal(90, change.NewUsedBytes);
        var error = Assert.Throws<QuotaExceededException>(() => change.EnsureFits(QuotaScope.Space));
        Assert.Equal("quota_exceeded", error.Code);
        Assert.Equal(QuotaScope.Space, error.Scope);
    }

    [Fact]
    public void Filling_exactly_the_quota_fits()
    {
        var change = new UsageCounter(90, 100, 80).Evaluate(10);

        Assert.True(change.Fits);
        Assert.Equal(100, change.NewUsedBytes);
    }

    [Fact]
    public void Without_a_quota_everything_fits_and_no_threshold_is_reported()
    {
        var change = new UsageCounter(1_000_000, null, null).Evaluate(long.MaxValue / 4);

        Assert.True(change.Fits);
        Assert.Null(change.ThresholdReached);
        Assert.Null(change.NewWarnedThreshold);
    }

    // Escenario: cruce del 80 %
    [Fact]
    public void Crossing_80_percent_is_reported_once()
    {
        var first = new UsageCounter(70, 100, null).Evaluate(15);

        Assert.True(first.Fits);
        Assert.Equal(85, first.NewUsedBytes);
        Assert.Equal(80, first.ThresholdReached);
        Assert.Equal(80, first.NewWarnedThreshold);

        var second = new UsageCounter(first.NewUsedBytes, 100, first.NewWarnedThreshold).Evaluate(5);

        Assert.True(second.Fits);
        Assert.Null(second.ThresholdReached);
        Assert.Equal(80, second.NewWarnedThreshold);
    }

    [Fact]
    public void Reaching_exactly_the_quota_reports_100_once()
    {
        var first = new UsageCounter(85, 100, 80).Evaluate(15);

        Assert.Equal(100, first.ThresholdReached);
        Assert.Equal(100, first.NewWarnedThreshold);
        Assert.Null(new UsageCounter(100, 100, 100).Evaluate(0).ThresholdReached);
    }

    [Fact]
    public void Jumping_from_below_80_to_the_full_quota_reports_100()
    {
        var change = new UsageCounter(10, 100, null).Evaluate(90);

        Assert.Equal(100, change.ThresholdReached);
        Assert.Equal(100, change.NewWarnedThreshold);
    }

    // Escenario: aviso del 100 % por rechazo
    [Fact]
    public void A_rejection_reports_100_once()
    {
        var first = new UsageCounter(95, 100, 80).Evaluate(10);

        Assert.False(first.Fits);
        Assert.Equal(95, first.NewUsedBytes);
        Assert.Equal(100, first.ThresholdReached);
        Assert.Equal(100, first.NewWarnedThreshold);

        var again = new UsageCounter(95, 100, 100).Evaluate(10);

        Assert.False(again.Fits);
        Assert.Null(again.ThresholdReached);
        Assert.Equal(100, again.NewWarnedThreshold);
    }

    // A threshold stored above the real usage (a rejection at half usage, or a raised quota) must not hide the next warning.
    [Fact]
    public void A_warned_threshold_above_the_usage_before_the_change_is_ignored()
    {
        var afterRejection = new UsageCounter(50, 100, 100).Evaluate(35);
        var raisedQuotaCrossing = new UsageCounter(700, 1000, 80).Evaluate(100);

        Assert.Equal((80, 80), (afterRejection.ThresholdReached, afterRejection.NewWarnedThreshold));
        Assert.Equal((80, 80), (raisedQuotaCrossing.ThresholdReached, raisedQuotaCrossing.NewWarnedThreshold));
    }

    // Bajadas de uso (§2.6)
    [Theory]
    [InlineData(100L, 100, -10L, 80, null)] // 100 -> 90: still >= 80, so warned drops to 80 and 100 can warn again
    [InlineData(100L, 100, -30L, null, null)] // 100 -> 70: cleared
    [InlineData(90L, 80, -20L, null, null)] // 90 -> 70: cleared
    [InlineData(90L, 80, -5L, 80, null)] // 90 -> 85: unchanged
    [InlineData(50L, null, -10L, null, null)]
    public void Releasing_usage_lowers_or_clears_the_warned_threshold(long used, int? warned, long delta, int? expectedWarned, int? reached)
    {
        var change = new UsageCounter(used, 100, warned).Evaluate(delta);

        Assert.True(change.Fits);
        Assert.Equal(used + delta, change.NewUsedBytes);
        Assert.Equal(expectedWarned, change.NewWarnedThreshold);
        Assert.Equal(reached, change.ThresholdReached);
    }

    [Fact]
    public void A_release_never_leaves_negative_usage_and_a_release_over_the_quota_always_fits()
    {
        Assert.Equal(0, new UsageCounter(5, 100, null).Evaluate(-50).NewUsedBytes);
        var over = new UsageCounter(150, 100, 100).Evaluate(-10);
        Assert.True(over.Fits);
        Assert.Equal(140, over.NewUsedBytes);
        Assert.True(new UsageCounter(150, 100, 100).Evaluate(0).Fits);
    }

    // Escenario: reemplazo con la cuota casi llena
    [Fact]
    public void Replacing_with_the_same_size_has_a_net_delta_of_zero_and_fits()
    {
        var replaced = Stored(1, 10, Pablo, current: true);
        var stored = Stored(2, 10, Pablo, current: true);

        var plan = UsagePlan.ForAdmission(stored, replaced);
        var change = new UsageCounter(95, 100, 80).Evaluate(plan.SpaceDeltaBytes);

        Assert.Equal(0, plan.SpaceDeltaBytes);
        Assert.True(change.Fits);
        Assert.Equal(95, change.NewUsedBytes);
        Assert.Equal([new UserUsageDelta(Pablo.OwnerUserId, 0)], plan.UserDeltas);
    }

    // Escenario: reemplazo de una Versión de otro autor
    [Fact]
    public void Replacing_a_Version_of_another_author_releases_the_author_and_charges_the_uploader()
    {
        var replaced = Stored(1, 10, Pablo, current: true);
        var stored = Stored(2, 12, Lucia, current: true);

        var plan = UsagePlan.ForAdmission(stored, replaced);

        Assert.Equal(2, plan.SpaceDeltaBytes);
        Assert.Equal(
            [new UserUsageDelta(Pablo.OwnerUserId, -10), new UserUsageDelta(Lucia.OwnerUserId, 12)],
            plan.UserDeltas);
    }

    [Fact]
    public void A_replacement_by_the_same_user_is_a_single_net_user_change_and_a_plain_add_charges_everything()
    {
        var same = UsagePlan.ForAdmission(Stored(2, 12, Pablo, true), Stored(1, 10, Pablo, true));
        var plain = UsagePlan.ForAdmission(Stored(2, 12, Lucia, true), null);

        Assert.Equal(2, same.SpaceDeltaBytes);
        Assert.Equal([new UserUsageDelta(Pablo.OwnerUserId, 2)], same.UserDeltas);
        Assert.Equal(12, plain.SpaceDeltaBytes);
        Assert.Equal([new UserUsageDelta(Lucia.OwnerUserId, 12)], plain.UserDeltas);
    }

    [Fact]
    public void The_usage_never_exceeds_the_quota_after_a_change_that_fits()
    {
        Gen.Select(Gen.Long[0, 1000], Gen.Long[0, 1000], Gen.Long[-1200, 1200], Gen.Int[0, 2].Select(i => i switch { 0 => (int?)null, 1 => 80, _ => 100 }))
            .Sample((quota, used, delta, warned) =>
            {
                var counter = new UsageCounter(used, quota, warned);
                var change = counter.Evaluate(delta);
                if (!change.Fits) return change.NewUsedBytes == used && delta > 0 && used + delta > quota;
                var grows = delta > 0;
                return change.NewUsedBytes >= 0 && (!grows || change.NewUsedBytes <= quota);
            }, iter: 1000);
    }

    private static FileVersion Stored(int blob, long size, PrincipalRef by, bool current) =>
        VersionHistoryTests.Version(blob, Day.AddHours(blob), by: by, size: size, current: current);
}
