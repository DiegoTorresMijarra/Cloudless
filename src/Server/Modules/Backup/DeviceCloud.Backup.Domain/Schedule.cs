namespace DeviceCloud.Backup.Domain;

/// <summary>When a Job runs (backup.md section 2.2): an interval or a cron, in an IANA time zone, with the agent-side conditions.</summary>
public sealed record Schedule
{
    private Schedule() { }

    public ScheduleKind Kind { get; private init; }
    public int? IntervalMinutes { get; private init; }
    public string? CronExpression { get; private init; }
    public string TimeZoneId { get; private init; } = "";
    public bool WifiOnly { get; private init; }
    public bool ChargingOnly { get; private init; }

    public static Schedule Interval(int minutes, string timeZoneId, bool wifiOnly = false, bool chargingOnly = false, JobLimits? limits = null)
    {
        limits ??= new JobLimits();
        RequireZone(timeZoneId);
        if (minutes < limits.MinIntervalMinutes || minutes > JobLimits.MaxIntervalMinutes)
            throw Invalid($"the interval must be between {limits.MinIntervalMinutes} and {JobLimits.MaxIntervalMinutes} minutes");
        return new Schedule
        {
            Kind = ScheduleKind.Interval, IntervalMinutes = minutes, TimeZoneId = timeZoneId, WifiOnly = wifiOnly, ChargingOnly = chargingOnly,
        };
    }

    public static Schedule Cron(string expression, string timeZoneId, bool wifiOnly = false, bool chargingOnly = false, JobLimits? limits = null)
    {
        limits ??= new JobLimits();
        RequireZone(timeZoneId);
        var cron = Domain.CronExpression.Parse(expression);
        if (cron.MinimumGap() < TimeSpan.FromMinutes(limits.MinIntervalMinutes))
            throw Invalid($"the cron fires more often than every {limits.MinIntervalMinutes} minutes");
        return new Schedule
        {
            Kind = ScheduleKind.Cron, CronExpression = cron.Text, TimeZoneId = timeZoneId, WifiOnly = wifiOnly, ChargingOnly = chargingOnly,
        };
    }

    /// <summary>The expected time between runs, used for the overdue rule: the interval, or the largest gap of the cron in the next 14 days.</summary>
    public TimeSpan NominalInterval(DateTimeOffset from)
    {
        if (Kind == ScheduleKind.Interval) return TimeSpan.FromMinutes(IntervalMinutes!.Value);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        var local = TimeZoneInfo.ConvertTime(from, zone).DateTime;
        return Domain.CronExpression.Parse(CronExpression!).NominalInterval(local);
    }

    private static void RequireZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) throw Invalid("the time zone is mandatory");
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out _)) throw Invalid($"'{timeZoneId}' is not an IANA time zone");
    }

    private static BackupDomainException Invalid(string why) => new(BackupErrorCodes.InvalidSchedule, why);
}
