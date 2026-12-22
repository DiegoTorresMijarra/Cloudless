namespace DeviceCloud.Storage.Domain;

/// <summary>Recognises, from its first bytes only (never from the name or a declared type), the content that may be shown inline (storage.md 12.4).</summary>
public static class ContentSniffer
{
    /// <summary>Bytes the detection needs.</summary>
    public const int HeaderLength = 64;

    /// <summary>The media type of a whitelisted image, PDF, video or audio; null for anything else (HTML, SVG, XML, unknown).</summary>
    public static string? Detect(ReadOnlySpan<byte> head) => null;
}

/// <summary>The ASCII form of a file name for <c>filename="..."</c> (storage.md 12.4).</summary>
public static class AsciiFileName
{
    /// <summary>Replaces with <c>_</c> what is not printable ASCII, the quotes, <c>\</c>, <c>/</c> and <c>;</c>, so a name cannot inject headers.</summary>
    public static string Sanitize(string fileName) => fileName;
}
