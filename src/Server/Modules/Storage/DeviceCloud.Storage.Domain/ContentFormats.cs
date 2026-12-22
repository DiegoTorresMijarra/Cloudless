namespace DeviceCloud.Storage.Domain;

/// <summary>Recognises, from its first bytes only (never from the name or a declared type), the content that may be shown inline (storage.md 12.4).</summary>
public static class ContentSniffer
{
    /// <summary>Bytes the detection needs.</summary>
    public const int HeaderLength = 64;

    /// <summary>The media type of a whitelisted image, PDF, video or audio; null for anything else (HTML, SVG, XML, unknown).</summary>
    public static string? Detect(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
            return "image/jpeg";
        if (header.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return "image/png";
        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8))
            return "image/gif";
        if (header.StartsWith("RIFF"u8) && header.Length >= 12)
            return header[8..12].SequenceEqual("WEBP"u8) ? "image/webp" : header[8..12].SequenceEqual("WAVE"u8) ? "audio/wav" : null;
        if (header.StartsWith("%PDF-"u8))
            return "application/pdf";
        if (header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8))
            return IsoBaseMedia(header[8..12]);
        if (header.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]))
            return header.IndexOf("webm"u8) >= 0 ? "video/webm" : "video/x-matroska";
        if (header.StartsWith("OggS"u8))
            return header.IndexOf("theora"u8) >= 0 ? "video/ogg" : "audio/ogg";
        if (header.StartsWith("fLaC"u8))
            return "audio/flac";
        return header.StartsWith("ID3"u8) || IsMp3Frame(header) ? "audio/mpeg" : null;
    }

    // Only the video and audio brands: HEIC, HEIF, AVIF and the rest share the "ftyp" box and are only downloaded.
    private static string? IsoBaseMedia(ReadOnlySpan<byte> brand) => System.Text.Encoding.Latin1.GetString(brand) switch
    {
        "isom" or "iso2" or "iso4" or "iso5" or "iso6" or "mp41" or "mp42" or "avc1" or "M4V " or "dash" or "MSNV" => "video/mp4",
        "M4A " or "M4B " => "audio/mp4",
        "qt  " => "video/quicktime",
        _ => null,
    };

    // MPEG audio Layer III frame header: 11 bits of sync, a defined version, a real bit rate and sample rate.
    private static bool IsMp3Frame(ReadOnlySpan<byte> h) =>
        h.Length >= 3 && h[0] == 0xFF && (h[1] & 0xE0) == 0xE0 && (h[1] & 0x18) != 0x08 && (h[1] & 0x06) == 0x02
        && (h[2] & 0xF0) is not (0 or 0xF0) && (h[2] & 0x0C) != 0x0C;
}
