using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;

namespace DeviceCloud.Unit.Tests.Agent;

public sealed class SchedulingTests
{
    private static readonly DateTimeOffset Ten = new(2026, 3, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
    private static readonly Guid Root = Guid.NewGuid();
    private readonly ScheduleEvaluator _evaluator = new();

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0, int year = 2026) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private static AgentJob Job(int? interval = 60, string? cron = null, bool enabled = true, bool runRequested = false) =>
        new(Guid.NewGuid(), "Fotos", 1, enabled, Root, default,
            new AgentSchedule(cron is null ? ScheduleKind.Interval : ScheduleKind.Cron, cron is null ? interval : null, cron, "Europe/Madrid", false, false),
            [new AgentJobSource("Fotos", "/home/lucia/Fotos", null)], null, runRequested);

    private static JobHistory History(DateTimeOffset anchor, bool runOpen = false, params SourceState[] sources) =>
        new(anchor, anchor, runOpen ? Open(anchor) : null, anchor, sources);

    private static LocalRun Open(DateTimeOffset startedAt) => new(
        Guid.NewGuid(), Guid.NewGuid(), 1, null, RunTrigger.Scheduled, LocalRunKind.Normal, LocalRunPhase.Uploading, Guid.NewGuid(), startedAt, null, null, null);

    private static SourceState Source(DateTimeOffset? verified, bool required = false, string name = "Fotos", Guid? root = null) =>
        new(Guid.Empty, 0, name, "/home/lucia/Fotos", root ?? Root, null, BaselineState.Established, verified, true, verified, required, SourceProbeState.Ok, 0);

    [Fact]
    public void Interval_is_due_once_the_time_since_the_last_start_has_passed()
    {
        var job = Job(60);
        Assert.Null(_evaluator.Evaluate(job, History(Ten), Ten.AddMinutes(59)));
        var due = _evaluator.Evaluate(job, History(Ten), Ten.AddMinutes(60));
        Assert.NotNull(due);
        Assert.Equal((RunTrigger.Scheduled, LocalRunKind.Normal, Ten.AddHours(1)), (due.Trigger, due.Kind, due.DueAt));
    }

    [Fact]
    public void Suspension_leaves_one_Run_due_on_wake_and_none_after_it()
    {
        var job = Job(60);
        var wake = Ten.AddHours(2);
        Assert.NotNull(_evaluator.Evaluate(job, History(Ten), wake));
        Assert.Null(_evaluator.Evaluate(job, History(wake), wake.AddSeconds(30)));
    }

    [Theory]
    [InlineData(3, 28, 2, 0, 3, 29, 1, 0)] // spring: 03:00 local exists once, after the gap
    [InlineData(10, 24, 1, 0, 10, 25, 2, 0)] // autumn: 03:00 local is unambiguous
    public void Cron_fires_at_its_local_hour_across_a_time_change(int month, int day, int hour, int minute, int dueMonth, int dueDay, int dueHour, int dueMinute)
    {
        var next = CronSchedule.TryParse("0 3 * * *")?.NextAfter(Utc(month, day, hour, minute), Madrid);
        Assert.Equal(Utc(dueMonth, dueDay, dueHour, dueMinute), next);
        Assert.Equal(next!.Value.AddDays(1), CronSchedule.TryParse("0 3 * * *")!.NextAfter(next.Value, Madrid));
    }

    [Fact]
    public void Cron_in_a_nonexistent_hour_fires_when_the_clock_resumes()
    {
        var cron = CronSchedule.TryParse("30 2 * * *");
        var next = cron?.NextAfter(Utc(3, 28, 12), Madrid);
        Assert.Equal(Utc(3, 29, 1), next);
        Assert.Equal(Utc(3, 30, 0, 30), cron!.NextAfter(next!.Value, Madrid));
    }

    [Fact]
    public void Cron_in_a_repeated_hour_fires_only_the_first_time()
    {
        var cron = CronSchedule.TryParse("30 2 * * *");
        var next = cron?.NextAfter(Utc(10, 24, 12), Madrid);
        Assert.Equal(Utc(10, 25, 0, 30), next);
        Assert.Equal(Utc(10, 26, 1, 30), cron!.NextAfter(next!.Value, Madrid));
    }

    [Fact]
    public void Several_missed_firings_are_recovered_once()
    {
        var job = Job(cron: "0 * * * *");
        var back = Ten.AddHours(5).AddMinutes(10);
        var due = _evaluator.Evaluate(job, History(Ten), back);
        Assert.Equal(Ten.AddHours(1), due?.DueAt);
        Assert.Null(_evaluator.Evaluate(job, History(back), back.AddMinutes(1)));
    }

    // The same table as the server's (tests/Unit/Backup/ScheduleTests.cs, issue 0104).
    [Theory]
    [InlineData("*/15 * * * *")]
    [InlineData("0,30 * * * *")]
    [InlineData("0 3 * * *")]
    [InlineData("0 3 * * 1")]
    [InlineData("0 3 * * 7")]
    [InlineData("0 8-18/2 * * 1-5")]
    [InlineData("0 3 20 * *")]
    [InlineData("0,30 9-10 * * *")]
    [InlineData("0 0 1 * 5")]
    [InlineData("0 */6 * * *")]
    public void Cron_accepts_the_grammar_of_the_server(string cron) => Assert.NotNull(CronSchedule.TryParse(cron));

    [Theory]
    [InlineData("0 0 L * *")]
    [InlineData("0 0 15W * *")]
    [InlineData("0 0 * * 1#2")]
    [InlineData("0 0 * * 5L")]
    [InlineData("0 0 0 * * *")]
    [InlineData("0 0 * *")]
    [InlineData("")]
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
    [InlineData("0 0 31 2 *")]
    [InlineData("0,,5 * * * *")]
    [InlineData("0 0 * * -1")]
    public void Cron_rejects_what_the_server_rejects(string cron)
    {
        Assert.NotNull(CronSchedule.TryParse("0 3 * * *"));
        Assert.Null(CronSchedule.TryParse(cron));
    }

    [Fact]
    public void Run_requested_is_a_manual_Run_at_once()
    {
        var due = _evaluator.Evaluate(Job(runRequested: true), History(Ten), Ten.AddMinutes(1));
        Assert.Equal(RunTrigger.Manual, due?.Trigger);
    }

    [Fact]
    public void Nothing_is_due_for_a_disabled_Job_and_an_open_Run_is_due_to_be_resumed()
    {
        Assert.NotNull(_evaluator.Evaluate(Job(), History(Ten), Ten.AddHours(2)));
        Assert.Null(_evaluator.Evaluate(Job(enabled: false, runRequested: true), History(Ten), Ten.AddHours(2)));
        Assert.Null(_evaluator.Evaluate(Job(enabled: false), History(Ten, runOpen: true), Ten.AddHours(2)));

        var history = History(Ten, runOpen: true);
        var due = _evaluator.Evaluate(Job(runRequested: true), history, Ten.AddMinutes(1));
        Assert.Equal((history.OpenRun, RunTrigger.Scheduled, Ten), (due?.Resume, due?.Trigger, due?.DueAt));
    }

    [Fact]
    public void Reconciliation_is_due_every_seven_days_and_when_required_or_the_Job_changed()
    {
        var job = Job(interval: 60 * 24 * 30);
        var now = Ten.AddDays(1);
        Assert.Null(_evaluator.Evaluate(job, History(Ten, false, Source(Ten)), now));
        Assert.Equal((LocalRunKind.FullVerify, Ten.AddDays(7)),
            Summary(_evaluator.Evaluate(job, History(Ten, false, Source(Ten)), Ten.AddDays(8))));
        foreach (var source in new[] { Source(Ten, required: true), Source(Ten, name: "Antes"), Source(Ten, root: Guid.NewGuid()) })
            Assert.Equal(LocalRunKind.FullVerify, _evaluator.Evaluate(job, History(Ten.AddHours(-1), false, source), now)?.Kind);

        static (LocalRunKind, DateTimeOffset) Summary(DueRun? due) => (due!.Kind, due.DueAt);
    }

    [Fact]
    public void A_failed_reconciliation_waits_for_the_pauta_to_try_again()
    {
        var job = Job(60);
        var attempt = Ten.AddDays(8);
        var history = History(attempt, false, Source(Ten));
        Assert.Null(_evaluator.Evaluate(job, history, attempt.AddMinutes(1)));
        Assert.Equal(LocalRunKind.FullVerify, _evaluator.Evaluate(job, history, attempt.AddHours(1))?.Kind);
    }
}
