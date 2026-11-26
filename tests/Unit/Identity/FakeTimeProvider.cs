namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Manually advanced <see cref="TimeProvider"/> for deterministic tests (no extra package needed).</summary>
internal sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
