namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>The ASCII form of a file name for <c>Content-Disposition</c> (storage.md 12.4).</summary>
public static class AsciiFileName
{
    /// <summary>Replaces with <c>_</c> what is not ASCII, the quotes, <c>\</c>, <c>/</c>, <c>;</c> and the control characters, so a name cannot inject headers.</summary>
    public static string Sanitize(string fileName)
    {
        var ascii = new System.Text.StringBuilder(fileName.Length);
        foreach (var rune in fileName.EnumerateRunes())
            ascii.Append(rune.Value is < 0x20 or > 0x7E or '"' or '\\' or '/' or ';' ? '_' : (char)rune.Value);
        return ascii.ToString();
    }
}
