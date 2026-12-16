namespace DeviceCloud.Backup.Domain;

public sealed record Schedule
{
    public ScheduleKind Kind => throw new NotImplementedException();
    public int? IntervalMinutes => throw new NotImplementedException();
    public string? CronExpression => throw new NotImplementedException();
    public string TimeZoneId => throw new NotImplementedException();
    public bool WifiOnly => throw new NotImplementedException();
    public bool ChargingOnly => throw new NotImplementedException();

    public static Schedule Interval(int minutes, string timeZoneId, bool wifiOnly = false, bool chargingOnly = false, JobLimits? limits = null) =>
        throw new NotImplementedException();

    public static Schedule Cron(string expression, string timeZoneId, bool wifiOnly = false, bool chargingOnly = false, JobLimits? limits = null) =>
        throw new NotImplementedException();

    public TimeSpan NominalInterval(DateTimeOffset from) => throw new NotImplementedException();
}
