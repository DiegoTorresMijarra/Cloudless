using System.Globalization;
using System.Text;

namespace DeviceCloud.Approvals.Contracts;

/// <summary>Names as they are shown to the person who confirms (mcp.md 5.5).</summary>
public static class DisplayText
{
    private const int MaxGraphemes = 64;

    /// <summary>Without control, bidirectional and zero width characters, in one line, at most 64 graphemes (or <paramref name="max"/>).</summary>
    public static string Clean(string text, int max = MaxGraphemes, string ellipsis = "…")
    {
        var clean = new StringBuilder(text.Length);
        var line = text.ReplaceLineEndings(" ");
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            // The "tag" characters (U+E0000–U+E007F) are invisible text, written as a surrogate pair.
            if (c == '\uDB40' && i + 1 < line.Length && line[i + 1] is >= '\uDC00' and <= '\uDC7F')
                i++;
            else if (c is '\t' or '\u2028' or '\u2029')
                clean.Append(' ');
            else if (!char.IsControl(c) && c is not ((>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') or '\u200E' or '\u200F' or '\u061C' or '\u00AD'
                         or (>= '\u200B' and <= '\u200D') or '\u2060' or '\uFEFF'))
                clean.Append(c);
        }
        var result = clean.ToString();
        var graphemes = new StringInfo(result);
        return graphemes.LengthInTextElements <= max ? result : graphemes.SubstringByTextElements(0, max) + ellipsis;
    }

    /// <summary><see cref="Clean"/> between angle quotes; the ones inside the name cannot close them.</summary>
    public static string Quote(string text, int max = MaxGraphemes) => "«" + Clean(text, max).Replace('«', '‹').Replace('»', '›') + "»";

    /// <summary>The first names, quoted, and «y N más» for the rest (mcp.md 5.5).</summary>
    public static string List(IReadOnlyList<string> names)
    {
        const int listed = 20;
        var list = string.Join(", ", names.Take(listed).Select(n => Quote(n)));
        return names.Count > listed ? $"{list} y {names.Count - listed} más" : list;
    }
}
