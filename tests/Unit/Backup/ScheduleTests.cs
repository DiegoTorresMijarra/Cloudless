using DeviceCloud.Backup.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0104, domain layer (ADR-0017): the schedule of a Job (backup.md section 2.2).</summary>
public class ScheduleTests
{
    private static readonly DateTimeOffset From = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private const string Madrid = "Europe/Madrid";

    [Fact]
    public void An_interval_of_60_minutes_with_wifi_only_is_valid_and_its_nominal_interval_is_60_minutes()
    {
        var schedule = Schedule.Interval(60, Madrid, wifiOnly: true);
        Assert.Equal(ScheduleKind.Interval, schedule.Kind);
        Assert.Equal(60, schedule.IntervalMinutes);
        Assert.True(schedule.WifiOnly);
        Assert.False(schedule.ChargingOnly);
        Assert.Equal(TimeSpan.FromMinutes(60), schedule.NominalInterval(From));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(43_200)]
    public void The_interval_bounds_are_admitted(int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), Schedule.Interval(minutes, Madrid).NominalInterval(From));

    [Theory]
    [InlineData(14)]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(43_201)]
    public void An_interval_out_of_range_is_rejected(int minutes) => AssertInvalid(() => Schedule.Interval(minutes, Madrid));

    [Fact]
    public void The_minimum_interval_is_a_setting()
    {
        AssertInvalid(() => Schedule.Interval(30, Madrid, limits: new JobLimits(MinIntervalMinutes: 60)));
        Assert.Equal(TimeSpan.FromMinutes(30), Schedule.Interval(30, Madrid, limits: new JobLimits(MinIntervalMinutes: 30)).NominalInterval(From));
    }

    [Fact]
    public void A_cron_every_six_hours_is_valid_and_its_nominal_interval_is_six_hours()
    {
        var schedule = Schedule.Cron("0 */6 * * *", Madrid);
        Assert.Equal(ScheduleKind.Cron, schedule.Kind);
        Assert.Equal("0 */6 * * *", schedule.CronExpression);
        Assert.Null(schedule.IntervalMinutes);
        Assert.Equal(TimeSpan.FromHours(6), schedule.NominalInterval(From));
    }

    [Theory]
    [InlineData("*/5 * * * *")]      // every 5 minutes: below MinIntervalMinutes
    [InlineData("0,10 * * * *")]     // a 10 minute gap between firings
    [InlineData("0 0 L * *")]
    [InlineData("0 0 15W * *")]
    [InlineData("0 0 * * 1#2")]
    [InlineData("0 0 * * 5L")]
    [InlineData("0 0 0 * * *")]      // six fields (seconds)
    [InlineData("0 0 * *")]          // four fields
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("60 * * * *")]
    [InlineData("* 24 * * *")]
    [InlineData("0 0 0 * *")]
    [InlineData("0 0 32 * *")]
    [InlineData("0 0 * 13 *")]
    [InlineData("0 0 * 0 *")]
    [InlineData("0 0 * * 8")]
    [InlineData("5-1 * * * *")]
    [InlineData("*/0 * * * *")]
    [InlineData("a * * * *")]
    [InlineData("0 0 * JAN *")]
    [InlineData("0 0 31 2 *")]       // never fires
    [InlineData("0,,5 * * * *")]
    [InlineData("0 0 * * MON")]
    [InlineData("0 0 * * -1")]
    public void An_unsupported_or_too_frequent_cron_is_rejected(string cron) => AssertInvalid(() => Schedule.Cron(cron, Madrid));

    [Fact]
    public void A_null_cron_is_rejected() => AssertInvalid(() => Schedule.Cron(null!, Madrid));

    [Theory]
    [InlineData("*/15 * * * *", 15)]
    [InlineData("0,30 * * * *", 30)]
    [InlineData("0 3 * * *", 24 * 60)]
    [InlineData("0 3 * * 1", 7 * 24 * 60)]
    [InlineData("0 3 * * 7", 7 * 24 * 60)]       // 7 is Sunday, as 0
    [InlineData("0 8-18/2 * * 1-5", 62 * 60)]     // Friday 18:00 to Monday 08:00
    public void Nominal_interval_of_known_crons(string cron, int expectedMinutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), Schedule.Cron(cron, Madrid).NominalInterval(From));
    }

    [Fact]
    public void A_monthly_cron_whose_firings_are_out_of_the_14_day_window_uses_the_gap_between_the_next_two_firings()
    {
        // 2026-12-01 + 14 days holds no 20th: the next two firings are 2026-12-20 and 2027-01-20 (31 days).
        var schedule = Schedule.Cron("0 3 20 * *", Madrid);
        Assert.Equal(TimeSpan.FromDays(31), schedule.NominalInterval(From));
    }

    [Fact]
    public void Lists_ranges_and_steps_combine()
    {
        var cron = CronExpression.Parse("0,30 9-10 * * *");
        var firings = cron.FiringsFrom(new DateTime(2026, 12, 1, 0, 0, 0)).Take(5).ToList();
        Assert.Equal(
            [new DateTime(2026, 12, 1, 9, 0, 0), new DateTime(2026, 12, 1, 9, 30, 0), new DateTime(2026, 12, 1, 10, 0, 0),
             new DateTime(2026, 12, 1, 10, 30, 0), new DateTime(2026, 12, 2, 9, 0, 0)], firings);
    }

    [Fact]
    public void When_both_day_of_month_and_day_of_week_are_restricted_either_matches()
    {
        // Standard cron: 2026-12-01 is a Tuesday; "0 0 1 * 5" fires on the 1st and on every Friday.
        var days = CronExpression.Parse("0 0 1 * 5").FiringsFrom(new DateTime(2026, 12, 1, 0, 0, 0)).Take(3).Select(d => d.Day).ToList();
        Assert.Equal([1, 4, 11], days);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Not/A Zone")]
    [InlineData("Mars/Olympus_Mons")]
    public void The_time_zone_is_mandatory_and_must_be_an_IANA_identifier(string zone)
    {
        AssertInvalid(() => Schedule.Interval(60, zone));
        AssertInvalid(() => Schedule.Cron("0 * * * *", zone));
    }

    [Fact]
    public void A_null_time_zone_is_rejected() => AssertInvalid(() => Schedule.Interval(60, null!));

    internal static void AssertInvalid(Action act)
    {
        var e = Assert.Throws<BackupDomainException>(act);
        Assert.Equal(BackupErrorCodes.InvalidSchedule, e.Code);
    }
}
