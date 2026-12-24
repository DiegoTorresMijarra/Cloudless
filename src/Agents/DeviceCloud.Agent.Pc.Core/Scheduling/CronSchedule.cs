namespace DeviceCloud.Agent.Pc.Core.Scheduling;

public sealed class CronSchedule
{
    public static CronSchedule? TryParse(string? text) => null;

    public DateTimeOffset? NextAfter(DateTimeOffset after, TimeZoneInfo zone) => null;
}
