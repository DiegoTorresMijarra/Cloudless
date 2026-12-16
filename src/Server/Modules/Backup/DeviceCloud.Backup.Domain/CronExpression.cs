namespace DeviceCloud.Backup.Domain;

/// <summary>
/// A five-field cron expression (minute hour day-of-month month day-of-week) evaluated on local wall-clock time (backup.md section 2.2). Supported:
/// <c>*</c>, <c>n</c>, <c>a-b</c>, lists, <c>*/n</c> and <c>a-b/n</c>; day-of-week 0 to 7 (0 and 7 are Sunday). Not supported: names, <c>L</c>,
/// <c>W</c>, <c>#</c>, <c>?</c> and seconds. When both day-of-month and day-of-week are restricted, either one matches (standard cron).
/// </summary>
public sealed class CronExpression
{
    private const int NominalWindowDays = 14;
    private const int MinimumGapWindowDays = 800;
    private const int MaxSearchDays = 366 * 8; // a Feb 29 schedule fires at least once in eight years
    private static readonly DateTime Reference = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

    private readonly bool[] _minutes;
    private readonly bool[] _hours;
    private readonly bool[] _daysOfMonth;
    private readonly bool[] _months;
    private readonly bool[] _daysOfWeek;
    private readonly bool _dayOfMonthRestricted;
    private readonly bool _dayOfWeekRestricted;
    private readonly int[] _timesOfDay; // minutes since midnight, ascending

    private CronExpression(string text, bool[] minutes, bool[] hours, bool[] daysOfMonth, bool[] months, bool[] daysOfWeek, bool domRestricted,
        bool dowRestricted)
    {
        Text = text;
        _minutes = minutes;
        _hours = hours;
        _daysOfMonth = daysOfMonth;
        _months = months;
        _daysOfWeek = daysOfWeek;
        _dayOfMonthRestricted = domRestricted;
        _dayOfWeekRestricted = dowRestricted;
        _timesOfDay = Enumerable.Range(0, 24).Where(h => hours[h]).SelectMany(h => Enumerable.Range(0, 60).Where(m => minutes[m]).Select(m => h * 60 + m)).ToArray();
    }

    public string Text { get; }

    /// <summary>Parses and validates the expression; a malformed, unsupported or never-firing one is <c>invalid_schedule</c>.</summary>
    public static CronExpression Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw Invalid("the cron expression is empty");
        var fields = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5) throw Invalid($"a cron expression has five fields, got {fields.Length}");

        var cron = new CronExpression(text.Trim(),
            Field(fields[0], 0, 59, "minute"), Field(fields[1], 0, 23, "hour"), Field(fields[2], 1, 31, "day of month"),
            Field(fields[3], 1, 12, "month"), FoldSunday(Field(fields[4], 0, 7, "day of week")),
            !fields[2].StartsWith('*'), !fields[4].StartsWith('*'));
        if (!cron.FiringsFrom(Reference).Take(1).Any()) throw Invalid("the cron expression never fires");
        return cron;
    }

    /// <summary>The firings at or after <paramref name="localStart"/>, in order, on local wall-clock time. Lazy.</summary>
    public IEnumerable<DateTime> FiringsFrom(DateTime localStart)
    {
        var start = DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified);
        var day = start.Date;
        var emptyRun = 0;
        for (; day < DateTime.MaxValue.Date; day = day.AddDays(1))
        {
            if (!DayMatches(day))
            {
                if (++emptyRun > MaxSearchDays) yield break;
                continue;
            }
            emptyRun = 0;
            foreach (var minuteOfDay in _timesOfDay)
            {
                var firing = day.AddMinutes(minuteOfDay);
                if (firing >= start) yield return firing;
            }
        }
    }

    /// <summary>
    /// The largest gap between consecutive firings in the 14 days from <paramref name="localStart"/>; when the window holds fewer than two firings,
    /// the gap between the next two.
    /// </summary>
    public TimeSpan NominalInterval(DateTime localStart)
    {
        var end = localStart.AddDays(NominalWindowDays);
        var window = FiringsFrom(localStart).TakeWhile(f => f < end).ToList();
        if (window.Count >= 2) return MaxGap(window);
        return GapOfFirstTwo(localStart);
    }

    /// <summary>The smallest gap between consecutive firings, over a window of about 800 days.</summary>
    public TimeSpan MinimumGap()
    {
        var end = Reference.AddDays(MinimumGapWindowDays);
        var min = TimeSpan.MaxValue;
        DateTime? previous = null;
        var count = 0;
        foreach (var f in FiringsFrom(Reference).TakeWhile(f => f < end))
        {
            count++;
            if (previous is { } p && f - p < min)
            {
                min = f - p;
                if (min <= TimeSpan.FromMinutes(1)) return min;
            }
            previous = f;
        }
        return count >= 2 ? min : GapOfFirstTwo(Reference);
    }

    private TimeSpan GapOfFirstTwo(DateTime from)
    {
        var two = FiringsFrom(from).Take(2).ToList();
        return two.Count == 2 ? two[1] - two[0] : throw Invalid("the cron expression fires fewer than twice");
    }

    private static TimeSpan MaxGap(List<DateTime> firings)
    {
        var max = TimeSpan.Zero;
        for (var i = 1; i < firings.Count; i++)
            if (firings[i] - firings[i - 1] > max) max = firings[i] - firings[i - 1];
        return max;
    }

    private bool DayMatches(DateTime day)
    {
        if (!_months[day.Month]) return false;
        var dom = _daysOfMonth[day.Day];
        var dow = _daysOfWeek[(int)day.DayOfWeek];
        return _dayOfMonthRestricted && _dayOfWeekRestricted ? dom || dow : dom && dow;
    }

    private static bool[] FoldSunday(bool[] dow)
    {
        dow[0] |= dow[7];
        return dow;
    }

    private static bool[] Field(string field, int min, int max, string name)
    {
        var set = new bool[max + 1];
        foreach (var part in field.Split(','))
        {
            if (part.Length == 0) throw Invalid($"empty item in the {name} field");
            var step = 1;
            var range = part;
            var slash = part.IndexOf('/');
            if (slash >= 0)
            {
                range = part[..slash];
                step = Number(part[(slash + 1)..], name);
                if (step < 1) throw Invalid($"the step of the {name} field must be at least 1");
            }

            int from, to;
            if (range == "*") (from, to) = (min, max == 7 ? 6 : max);
            else if (range.Contains('-'))
            {
                var ends = range.Split('-');
                if (ends.Length != 2) throw Invalid($"malformed range in the {name} field");
                (from, to) = (Number(ends[0], name), Number(ends[1], name));
            }
            else
            {
                from = Number(range, name);
                to = slash >= 0 ? throw Invalid($"a step needs * or a range in the {name} field") : from;
            }
            if (from < min || to > max || from > to) throw Invalid($"value out of range in the {name} field");
            for (var v = from; v <= to; v += step) set[v] = true;
        }
        return set;
    }

    private static int Number(string s, string field)
    {
        if (s.Length == 0 || s.Length > 4 || !s.All(char.IsAsciiDigit)) throw Invalid($"unsupported value '{s}' in the {field} field");
        return int.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static BackupDomainException Invalid(string why) => new(BackupErrorCodes.InvalidSchedule, why);
}
