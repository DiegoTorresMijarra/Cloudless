using System.Globalization;
using System.Text;

namespace S2.McpServer.Mcp;

/// <summary>Names of nodes are untrusted text (mcp.md 5.5).</summary>
public static class DisplayText
{
    public const int MaxNameChars = 64;
    public const int MaxListedTargets = 20;

    /// <summary>
    /// Line breaks and tabs become a space; control characters and every Unicode "format" character (bidi
    /// overrides, zero width and the rest of Cf) disappear; then it is cut at <paramref name="maxChars"/>
    /// graphemes and, because one grapheme has no length limit, at four UTF-16 units per grapheme.
    /// </summary>
    public static string Sanitize(string name, int maxChars = MaxNameChars)
    {
        var clean = new StringBuilder(name.Length);
        foreach (var rune in name.EnumerateRunes())
        {
            if (rune.Value is '\r' or '\n' or '\t' or 0x85 or 0x2028 or 0x2029)
            {
                clean.Append(' ');
            }
            else if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format))
            {
                clean.Append(rune.ToString());
            }
        }

        return Truncate(clean.ToString(), maxChars);
    }

    public static string Quote(string name) =>
        "«" + name.Replace("\\", "\\\\").Replace("«", "\\«").Replace("»", "\\»") + "»";

    public static string Targets(IReadOnlyList<string> names)
    {
        var listed = string.Join(", ", names.Take(MaxListedTargets).Select(name => Quote(Sanitize(name))));
        return names.Count > MaxListedTargets ? $"{listed} y {names.Count - MaxListedTargets} más" : listed;
    }

    private static string Truncate(string text, int maxChars)
    {
        var maxLength = 4 * maxChars;
        var kept = new StringBuilder();
        var graphemes = StringInfo.GetTextElementEnumerator(text);
        for (var count = 0; graphemes.MoveNext(); count++)
        {
            var grapheme = graphemes.GetTextElement();
            if (count < maxChars && kept.Length + grapheme.Length <= maxLength)
            {
                kept.Append(grapheme);
                continue;
            }

            if (kept.Length == 0)
            {
                foreach (var rune in grapheme.EnumerateRunes().TakeWhile(_ => kept.Length < maxLength - 1))
                {
                    kept.Append(rune.ToString());
                }
            }

            return kept.ToString().TrimEnd() + "…";
        }

        return kept.ToString();
    }
}
