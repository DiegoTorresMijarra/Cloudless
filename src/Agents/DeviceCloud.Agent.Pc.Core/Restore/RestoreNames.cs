using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Core.Restore;

/// <summary>Turns names that come from the server, which are not trusted, into names of this device.</summary>
public static class RestoreNames
{
    private const int MaxLength = 255;

    /// <summary>Always a single valid segment: never a separator, a drive, a stream, "." or "..".</summary>
    public static string Sanitize(string name, PathRules rules)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(rules);
        var windows = IsWindows(rules);

        var builder = new StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsHighSurrogate(c) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
            {
                builder.Append(c).Append(name[++i]);
                continue;
            }

            var invalid = char.IsSurrogate(c)
                || c is '/' or '\0'
                || (windows && (c < ' ' || "<>:\"\\|?*".Contains(c, StringComparison.Ordinal)));
            builder.Append(invalid ? '_' : c);
        }

        var safe = builder.ToString() switch
        {
            "." => "_",
            ".." => "__",
            var other => windows ? other.TrimEnd('.', ' ') : other,
        };
        if (safe.Length == 0)
            safe = "_";

        safe = Fit(safe, "", rules);
        return rules.IsValidName(safe) ? safe : Fit("_" + safe, "", rules);
    }

    /// <summary><c>name (n).ext</c>, shortening the name if needed.</summary>
    public static string WithSuffix(string name, int number, PathRules rules)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(rules);
        return Fit(name, $" ({number.ToString(System.Globalization.CultureInfo.InvariantCulture)})", rules);
    }

    /// <summary>The whole name followed by <paramref name="tail"/>, shortening the name if needed.</summary>
    internal static string Append(string name, string tail, PathRules rules) =>
        Cut(name, MaxLength - Length(tail, rules), rules) + tail;

    /// <summary>Puts <paramref name="suffix"/> before the extension and keeps the result within the length limit.</summary>
    private static string Fit(string name, string suffix, PathRules rules)
    {
        var dot = name.LastIndexOf('.');
        var (stem, extension) = dot > 0 && dot < name.Length - 1 ? (name[..dot], name[dot..]) : (name, "");
        var budget = MaxLength - Length(suffix, rules) - Length(extension, rules);
        if (budget < 1)
        {
            (stem, extension) = (name, "");
            budget = MaxLength - Length(suffix, rules);
        }

        var result = Cut(stem, budget, rules) + suffix + extension;

        // A cut may leave a dot or a space at the end, which Windows does not accept.
        return IsWindows(rules) && extension.Length == 0 ? result.TrimEnd('.', ' ') : result;
    }

    private static bool IsWindows(PathRules rules) => rules.Separator == '\\';

    private static int Length(string text, PathRules rules) =>
        IsWindows(rules) ? text.Length : Encoding.UTF8.GetByteCount(text);

    private static string Cut(string text, int budget, PathRules rules)
    {
        if (Length(text, rules) <= budget)
            return text;

        var used = 0;
        var end = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            used += IsWindows(rules) ? rune.Utf16SequenceLength : rune.Utf8SequenceLength;
            if (used > budget)
                break;
            end += rune.Utf16SequenceLength;
        }

        return text[..end];
    }
}
