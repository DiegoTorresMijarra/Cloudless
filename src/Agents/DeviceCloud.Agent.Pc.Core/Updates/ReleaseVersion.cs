using System.Text.RegularExpressions;

namespace DeviceCloud.Agent.Pc.Core.Updates;

/// <summary>Compares SemVer 2.0 versions. Anything that is not one, or is absurdly long, is never newer.</summary>
public static partial class ReleaseVersion
{
    private const int LongestVersion = 64;

    // \z and not $: a trailing line break must not pass.
    [GeneratedRegex(
        @"\A(?<major>0|[1-9][0-9]*)\.(?<minor>0|[1-9][0-9]*)\.(?<patch>0|[1-9][0-9]*)(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z.-]+)?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex SemVer();

    public static bool IsNewer(string? candidate, string? current) =>
        Match(candidate) is { } a && Match(current) is { } b && Compare(a, b) > 0;

    private static Match? Match(string? version) =>
        version is { Length: <= LongestVersion } && SemVer().Match(version) is { Success: true } match ? match : null;

    private static int Compare(Match a, Match b)
    {
        foreach (var part in (string[])["major", "minor", "patch"])
        {
            var order = CompareNumbers(a.Groups[part].Value, b.Groups[part].Value);
            if (order != 0)
                return order;
        }

        var (left, right) = (a.Groups["pre"].Value, b.Groups["pre"].Value);
        if (left.Length == 0 || right.Length == 0)
            return right.Length.CompareTo(0) - left.Length.CompareTo(0); // a release goes after its pre-releases

        var x = left.Split('.');
        var y = right.Split('.');
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            var (xNumber, yNumber) = (x[i].All(char.IsAsciiDigit), y[i].All(char.IsAsciiDigit));
            var order = xNumber && yNumber ? CompareNumbers(x[i], y[i])
                : xNumber ? -1
                : yNumber ? 1
                : string.CompareOrdinal(x[i], y[i]);
            if (order != 0)
                return order;
        }

        return x.Length.CompareTo(y.Length);
    }

    // Digits of any length, without overflow.
    private static int CompareNumbers(string a, string b)
    {
        var (x, y) = (a.TrimStart('0'), b.TrimStart('0'));
        return x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
    }
}
