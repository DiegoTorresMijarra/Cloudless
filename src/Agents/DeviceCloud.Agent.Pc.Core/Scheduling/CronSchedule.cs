using System.Globalization;

namespace DeviceCloud.Agent.Pc.Core.Scheduling;

/// <summary>
/// The cron of the pauta: five fields, the same grammar as the server's <c>CronExpression</c> (issue 0104).
/// With both the day of month and the day of week restricted, either of them matches.
/// </summary>
public sealed class CronSchedule
{
    private const int SearchDays = 366 * 8;

    private readonly bool[] _minutes, _hours, _days, _months, _weekdays;
    private readonly bool _dayOrWeekday;

    private CronSchedule(bool[] minutes, bool[] hours, bool[] days, bool[] months, bool[] weekdays, bool dayOrWeekday)
    {
        (_minutes, _hours, _days, _months, _weekdays, _dayOrWeekday) = (minutes, hours, days, months, weekdays, dayOrWeekday);
    }

    public static CronSchedule? TryParse(string? text)
    {
        var fields = text?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields is not { Length: 5 }
            || Field(fields[0], 0, 59) is not { } minutes
            || Field(fields[1], 0, 23) is not { } hours
            || Field(fields[2], 1, 31) is not { } days
            || Field(fields[3], 1, 12) is not { } months
            || Field(fields[4], 0, 7) is not { } weekdays)
            return null;
        // 7 is Sunday too.
        weekdays[0] |= weekdays[7];
        var schedule = new CronSchedule(minutes, hours, days, months, weekdays, fields[2][0] != '*' && fields[4][0] != '*');
        return schedule.LocalFirings(new DateTime(2000, 1, 1)).Any() ? schedule : null;
    }

    /// <summary>
    /// The first firing after <paramref name="after"/>, by the wall clock of <paramref name="zone"/>: a time that the clock skips fires
    /// when it resumes, and a repeated one fires the first time only.
    /// </summary>
    public DateTimeOffset? NextAfter(DateTimeOffset after, TimeZoneInfo zone)
    {
        var start = TimeZoneInfo.ConvertTime(after, zone).DateTime.AddHours(-3);
        foreach (var local in LocalFirings(start))
        {
            var instant = Instant(local, zone);
            if (instant > after)
                return instant;
        }

        return null;
    }

    private static DateTimeOffset Instant(DateTime local, TimeZoneInfo zone)
    {
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        // The larger offset is the first of the two occurrences.
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private IEnumerable<DateTime> LocalFirings(DateTime from)
    {
        for (var day = from.Date; day < from.Date.AddDays(SearchDays); day = day.AddDays(1))
        {
            bool inMonth = _days[day.Day], inWeek = _weekdays[(int)day.DayOfWeek];
            if (!_months[day.Month] || !(_dayOrWeekday ? inMonth || inWeek : inMonth && inWeek))
                continue;
            for (var hour = 0; hour < 24; hour++)
            {
                if (!_hours[hour])
                    continue;
                for (var minute = 0; minute < 60; minute++)
                {
                    var time = day.AddHours(hour).AddMinutes(minute);
                    if (_minutes[minute] && time >= from)
                        yield return time;
                }
            }
        }
    }

    // "*", n, a-b, lists and steps over "*" or a range.
    private static bool[]? Field(string field, int min, int max)
    {
        var values = new bool[max + 1];
        foreach (var part in field.Split(','))
        {
            var slash = part.Split('/');
            var step = 1;
            if (slash.Length > 2 || (slash.Length == 2 && (!Number(slash[1], out step) || step == 0)))
                return null;
            int from = min, to = max;
            if (slash[0] != "*")
            {
                var range = slash[0].Split('-');
                if (range.Length > 2 || !Number(range[0], out from))
                    return null;
                to = from;
                if (range.Length == 2 && !Number(range[1], out to))
                    return null;
                if ((range.Length == 1 && slash.Length == 2) || from < min || to > max || from > to)
                    return null;
            }

            for (var value = from; value <= to; value += step)
                values[value] = true;
        }

        return values;
    }

    private static bool Number(string text, out int value)
    {
        value = 0;
        return text.Length is > 0 and <= 4 && text.All(char.IsAsciiDigit) && int.TryParse(text, CultureInfo.InvariantCulture, out value);
    }
}
