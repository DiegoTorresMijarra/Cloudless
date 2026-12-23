namespace DeviceCloud.Backup.Domain;

/// <summary>A SemVer 2.0 version, only to tell whether one is newer than another. Build metadata is ignored.</summary>
public sealed class SemanticVersion : IComparable<SemanticVersion>
{
    private const int MaxLength = 256;

    private readonly string[] _core;
    private readonly string[] _preRelease;

    private SemanticVersion(string[] core, string[] preRelease)
    {
        _core = core;
        _preRelease = preRelease;
    }

    public static bool TryParse(string? text, out SemanticVersion? version)
    {
        version = null;
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength) return false;

        var plus = text.IndexOf('+');
        if (plus >= 0)
        {
            if (!text[(plus + 1)..].Split('.').All(IsIdentifier)) return false;
            text = text[..plus];
        }

        var dash = text.IndexOf('-');
        string[] preRelease = dash < 0 ? [] : text[(dash + 1)..].Split('.');
        if (!preRelease.All(p => IsIdentifier(p) && (!IsDigits(p) || IsNumber(p)))) return false;

        var core = (dash < 0 ? text : text[..dash]).Split('.');
        if (core.Length != 3 || !core.All(IsNumber)) return false;

        version = new SemanticVersion(core, preRelease);
        return true;
    }

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null) return 1;
        for (var i = 0; i < _core.Length; i++)
        {
            var part = CompareNumbers(_core[i], other._core[i]);
            if (part != 0) return part;
        }

        // A version with a pre-release has lower precedence than the same version without it.
        if (_preRelease.Length == 0 || other._preRelease.Length == 0)
            return other._preRelease.Length.CompareTo(_preRelease.Length);
        for (var i = 0; i < Math.Min(_preRelease.Length, other._preRelease.Length); i++)
        {
            var part = CompareIdentifiers(_preRelease[i], other._preRelease[i]);
            if (part != 0) return part;
        }
        return _preRelease.Length.CompareTo(other._preRelease.Length);
    }

    /// <summary>True when both are versions and <paramref name="candidate"/> has higher precedence than <paramref name="current"/>.</summary>
    public static bool IsNewer(string? candidate, string? current) =>
        TryParse(candidate, out var newer) && TryParse(current, out var older) && newer!.CompareTo(older) > 0;

    private static bool IsIdentifier(string text) => text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private static bool IsDigits(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);

    private static bool IsNumber(string text) => IsDigits(text) && (text.Length == 1 || text[0] != '0');

    // Numbers have no leading zeros, so the longer one is greater; this has no overflow.
    private static int CompareNumbers(string a, string b) =>
        a.Length != b.Length ? a.Length.CompareTo(b.Length) : Math.Sign(string.CompareOrdinal(a, b));

    private static int CompareIdentifiers(string a, string b) => (IsDigits(a), IsDigits(b)) switch
    {
        (true, true) => CompareNumbers(a, b),
        (true, false) => -1,
        (false, true) => 1,
        _ => Math.Sign(string.CompareOrdinal(a, b)),
    };
}
