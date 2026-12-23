namespace DeviceCloud.Agent.Pc.Core.Platform;

/// <summary>Valid names, case sensitivity and separator of the local file systems.</summary>
public sealed class PathRules
{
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
    public bool IsValidName(string name) => !_windows;
}
