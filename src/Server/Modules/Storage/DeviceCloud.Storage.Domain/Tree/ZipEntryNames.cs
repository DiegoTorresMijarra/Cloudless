namespace DeviceCloud.Storage.Domain;

/// <summary>
/// The names of the entries of one folder of a ZIP (storage.md 12.5): safe to extract on Windows and unique without regard to case, among
/// files and folders together. One instance per folder.
/// </summary>
public sealed class ZipEntryNames
{
    private const string Forbidden = "\\/:*?\"<>|";

    private static readonly HashSet<string> Reserved = new(
        ["CON", "PRN", "AUX", "NUL", .. "123456789¹²³".SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })],
        StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A single segment: no separators, no control characters, no trailing dots or spaces, no reserved device name, never empty.</summary>
    public static string Sanitize(string name)
    {
        var safe = string.Create(name.Length, name, static (chars, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                chars[i] = char.IsControl(source[i]) || Forbidden.Contains(source[i]) ? '_' : source[i];
        }).TrimEnd('.', ' ');
        if (safe.Length == 0)
            return "_";
        var dot = safe.IndexOf('.');
        var stem = (dot < 0 ? safe : safe[..dot]).TrimEnd(' ');
        return Reserved.Contains(stem) ? "_" + safe : safe;
    }

    /// <summary>The sanitized name, with <c> (n)</c> before the extension (after the whole name of a folder) if it is already taken.</summary>
    public string Reserve(string name, bool isDirectory)
    {
        var safe = Sanitize(name);
        if (_used.Add(safe))
            return safe;
        var dot = isDirectory ? -1 : safe.LastIndexOf('.');
        var (stem, extension) = dot > 0 ? (safe[..dot], safe[dot..]) : (safe, "");
        for (var n = 2; ; n++)
        {
            var candidate = $"{stem} ({n}){extension}";
            if (_used.Add(candidate))
                return candidate;
        }
    }
}
