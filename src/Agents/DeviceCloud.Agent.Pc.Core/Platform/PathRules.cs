using System.Text;

namespace DeviceCloud.Agent.Pc.Core.Platform;

/// <summary>Valid names, case sensitivity and separator of the local file systems.</summary>
public sealed class PathRules
{
    private const int MaxNameLength = 255;

    private static readonly HashSet<string> ReservedWindowsNames = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })],
        StringComparer.OrdinalIgnoreCase);

    private readonly bool _windows;

    private PathRules(char separator, bool caseSensitive, bool windows)
    {
        Separator = separator;
        CaseSensitive = caseSensitive;
        _windows = windows;
    }

    public static PathRules Linux { get; } = new('/', caseSensitive: true, windows: false);

    public static PathRules Windows { get; } = new('\\', caseSensitive: false, windows: true);

    public char Separator { get; }

    public bool CaseSensitive { get; }

    public StringComparer NameComparer => CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>Whether <paramref name="name"/> is a single segment that can be created here.</summary>
    public bool IsValidName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name is "" or "." or "..")
            return false;

        return _windows ? IsValidWindowsName(name) : IsValidLinuxName(name);
    }

    private static bool IsValidLinuxName(string name) =>
        name.IndexOfAny(['/', '\0']) < 0 && Encoding.UTF8.GetByteCount(name) <= MaxNameLength;

    private static bool IsValidWindowsName(string name)
    {
        if (name.Length > MaxNameLength || name[^1] is '.' or ' ')
            return false;
        if (name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c, StringComparison.Ordinal)))
            return false;

        // Device names stay reserved with any extension.
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        return !ReservedWindowsNames.Contains((dot < 0 ? name : name[..dot]).TrimEnd(' '));
    }
}
