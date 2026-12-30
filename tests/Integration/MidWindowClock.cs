namespace DeviceCloud.Integration.Tests;

/// <summary>
/// A clock stopped in the middle of a 60 s denial aggregation window, so repeated denials land in one entry: with the real clock they can
/// straddle two windows. It stands in the near future, not the past, so the login cookie does not expire.
/// </summary>
internal sealed class MidWindowClock : TimeProvider
{
    private readonly DateTimeOffset _now;

    public MidWindowClock()
    {
        var now = DateTimeOffset.UtcNow;
        _now = now.AddTicks(TimeSpan.TicksPerMinute * 3 / 2 - now.UtcTicks % TimeSpan.TicksPerMinute);
    }

    public override DateTimeOffset GetUtcNow() => _now;
}
