namespace DeviceCloud.Backup.Domain;

public sealed class CronExpression
{
    public string Text => throw new NotImplementedException();
    public static CronExpression Parse(string text) => throw new NotImplementedException();
    public IEnumerable<DateTime> FiringsFrom(DateTime localStart) => throw new NotImplementedException();
    public TimeSpan NominalInterval(DateTime localStart) => throw new NotImplementedException();
    public TimeSpan MinimumGap() => throw new NotImplementedException();
}
