using CsCheck;
using DeviceCloud.Backup.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>
/// Issue 0104, domain layer (ADR-0017): the nominal interval of a cron (the largest gap between consecutive firings in the next 14 days) is never
/// lower than the real minimum gap, checked against a brute-force oracle that walks the window minute by minute with its own set-membership matcher.
/// Cases: <c>DC_PROPERTY_CASES</c>; replay with <c>DC_PROPERTY_SEED</c>.
/// </summary>
[Trait("Category", "Property")]
public class CronNominalIntervalPropertyTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 10, 0, 0);

    private static int Cases() =>
        int.TryParse(Environment.GetEnvironmentVariable("DC_PROPERTY_CASES"), out var n) && n > 0 ? n : 300;

    private static string? Seed => Environment.GetEnvironmentVariable("DC_PROPERTY_SEED") is { Length: > 0 } s ? s : null;

    public sealed record Spec(int[] Minutes, int[] Hours, int? DayOfMonth, int[] Months, int? DayOfWeek)
    {
        public string Text =>
            $"{Join(Minutes)} {Join(Hours)} {(DayOfMonth?.ToString() ?? "*")} {(Months.Length == 12 ? "*" : Join(Months))} {(DayOfWeek?.ToString() ?? "*")}";

        private static string Join(int[] v) => string.Join(',', v.Distinct().OrderBy(x => x));

        public bool Matches(DateTime t) =>
            Minutes.Contains(t.Minute) && Hours.Contains(t.Hour) && Months.Contains(t.Month)
            && (DayOfMonth is null || t.Day == DayOfMonth) && (DayOfWeek is null || (int)t.DayOfWeek == DayOfWeek);
    }

    private static Gen<int[]> Subset(int min, int max, int maxCount) => Gen.Int[min, max].List[1, maxCount].Select(l => l.Distinct().ToArray());

    private static readonly Gen<Spec> SpecGen =
        Gen.Select(Subset(0, 59, 6), Subset(0, 23, 6), Gen.Int[0, 28].Select(v => v == 0 ? (int?)null : v), Subset(1, 12, 12), Gen.Int[-1, 6].Select(v => v < 0 ? (int?)null : v))
            .Where((_, _, dom, _, dow) => dom is null || dow is null) // both restricted means OR: the oracle keeps to the plain case
            .Select((m, h, dom, mo, dow) => new Spec(m, h, dom, mo, dow));

    [Fact]
    public void The_nominal_interval_is_the_largest_gap_and_never_lower_than_the_real_minimum_gap()
    {
        SpecGen.Sample(spec =>
        {
            var firings = new List<DateTime>();
            for (var t = Start; t < Start.AddDays(14); t = t.AddMinutes(1))
                if (spec.Matches(t)) firings.Add(t);
            if (firings.Count < 2) return; // outside the window the nominal interval is defined by the next two firings (its own test)

            var gaps = firings.Zip(firings.Skip(1), (a, b) => b - a).ToList();
            var cron = CronExpression.Parse(spec.Text);
            var nominal = cron.NominalInterval(Start);
            Assert.True(nominal >= gaps.Min(), $"{spec.Text}: nominal {nominal} < minimum gap {gaps.Min()}");
            Assert.Equal(gaps.Max(), nominal);
            Assert.Equal(firings, cron.FiringsFrom(Start).TakeWhile(f => f < Start.AddDays(14)).ToList());
        }, iter: Cases(), seed: Seed);
    }
}
