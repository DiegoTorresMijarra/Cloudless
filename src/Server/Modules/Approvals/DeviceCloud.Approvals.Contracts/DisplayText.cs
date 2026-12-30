using System.Globalization;
using System.Text;

namespace DeviceCloud.Approvals.Contracts;

/// <summary>Names as they are shown to the person who confirms (mcp.md 5.5).</summary>
public static class DisplayText
{
    private const int DefaultMaxGraphemes = 64;

    /// <summary>Without control, bidirectional and zero width characters, in one line, at most 64 graphemes unless told otherwise.</summary>
    public static string Clean(string text) => Clean(text, DefaultMaxGraphemes);

    /// <summary>As above with another limit. A separate name keeps the method group <c>Select(DisplayText.Clean)</c> unambiguous.</summary>
    public static string CleanUpTo(string text) => Clean(text, int.MaxValue);

    private static string Clean(string text, int maxGraphemes)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var c in text.ReplaceLineEndings(" "))
        {
            if (c is '\t' or '\u2028' or '\u2029')
                clean.Append(' ');
            else if (!char.IsControl(c) && c is not ((>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') or '\u200E' or '\u200F'
                         or (>= '\u200B' and <= '\u200D') or '\u2060' or '\uFEFF'))
                clean.Append(c);
        }
        var result = clean.ToString();
        var graphemes = new StringInfo(result);
        return graphemes.LengthInTextElements <= maxGraphemes ? result : graphemes.SubstringByTextElements(0, maxGraphemes) + "…";
    }

    /// <summary><see cref="Clean"/> between angle quotes; the ones inside the name cannot close them.</summary>
    public static string Quote(string text) => "«" + Clean(text).Replace('«', '‹').Replace('»', '›') + "»";
}
