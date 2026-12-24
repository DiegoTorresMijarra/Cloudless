using System.Globalization;
using System.Text.RegularExpressions;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>Reads <c>--at</c>: an instant with its offset, or a day, which stands for its last millisecond in the local zone.</summary>
public static partial class RestoreAt
{
    private const string Sent = "yyyy-MM-ddTHH:mm:ss.fffZ";

    public static bool TryParse(string text, TimeZoneInfo zone, out string at)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(zone);
        at = string.Empty;
        DateTime instant;
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            if (day == DateOnly.MaxValue)
                return false;

            var next = day.AddDays(1).ToDateTime(TimeOnly.MinValue);
            // Midnight may not exist on the day the clocks go forward, and may happen twice on the day they go back.
            while (zone.IsInvalidTime(next))
                next = next.AddMinutes(15);
            var offset = zone.IsAmbiguousTime(next) ? zone.GetAmbiguousTimeOffsets(next).Max() : zone.GetUtcOffset(next);
            instant = (next - offset).AddMilliseconds(-1);
        }
        else if (Instant().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            instant = parsed.UtcDateTime;
        }
        else
        {
            return false;
        }

        at = instant.ToString(Sent, CultureInfo.InvariantCulture);
        return true;
    }

    [GeneratedRegex(@"^\d{4}-\d\d-\d\dT\d\d:\d\d(:\d\d(\.\d+)?)?(Z|[+-]\d\d:\d\d)\z")]
    private static partial Regex Instant();
}
