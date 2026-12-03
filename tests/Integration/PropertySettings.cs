namespace DeviceCloud.Integration.Tests;

/// <summary>Number of cases (<c>DC_PROPERTY_CASES</c>) and optional seed (<c>DC_PROPERTY_SEED</c>) of the property tests (Category=Property).</summary>
internal static class PropertySettings
{
    public const int DefaultCases = 25;

    public static int Cases(int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable("DC_PROPERTY_CASES"), out var n) && n > 0 ? n : fallback;

    public static string? Seed => Environment.GetEnvironmentVariable("DC_PROPERTY_SEED") is { Length: > 0 } s ? s : null;
}
