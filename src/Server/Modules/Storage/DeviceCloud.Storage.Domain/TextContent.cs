using System.Text;

namespace DeviceCloud.Storage.Domain;

/// <summary>A piece of a text file: the text and where it starts and ends (exclusive) inside the file, in bytes.</summary>
public sealed record TextSlice(string Text, long Offset, long EndOffset);

/// <summary>
/// What is text and how a tramo of it is cut (mcp.md 6.1): UTF-8 with or without BOM, or UTF-16 with BOM, with no binary signature and no null
/// byte outside UTF-16. The encoding is decided by the header of the file, never by its name.
/// </summary>
public sealed class TextEncodingInfo
{
    /// <summary>Extra bytes a reader needs: the most a start can move forward to reach a character boundary.</summary>
    public const int Lookahead = 3;

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding StrictUtf16Le = new UnicodeEncoding(false, false, true);
    private static readonly Encoding StrictUtf16Be = new UnicodeEncoding(true, false, true);

    public static TextEncodingInfo Utf8 { get; } = new("utf-8", StrictUtf8, 0);

    private readonly Encoding _encoding;

    private TextEncodingInfo(string name, Encoding encoding, int bomLength) => (Name, _encoding, BomLength) = (name, encoding, bomLength);

    public string Name { get; }
    public int BomLength { get; }
    private bool IsUtf16 => _encoding != StrictUtf8;

    /// <summary>Null if the header says the file is not text. <paramref name="header"/> is the start of the file, up to <see cref="ContentSniffer.HeaderLength"/> bytes.</summary>
    public static TextEncodingInfo? Detect(ReadOnlySpan<byte> header, long fileSize)
    {
        if (header is [0xFF, 0xFE, ..])
            return new("utf-16le", StrictUtf16Le, 2);
        if (header is [0xFE, 0xFF, ..])
            return new("utf-16be", StrictUtf16Be, 2);
        if (ContentSniffer.Detect(header) is not null)
            return null;
        var found = header is [0xEF, 0xBB, 0xBF, ..] ? new TextEncodingInfo("utf-8", StrictUtf8, 3) : Utf8;
        // The header is checked like any tramo, so a binary start does not let a later tramo pass as text.
        var end = header.Length < fileSize ? CompleteUtf8Length(header) : header.Length;
        return found.Decode(header[Math.Min(found.BomLength, end)..end]) is null ? null : found;
    }

    /// <summary>
    /// The tramo that starts at <paramref name="offset"/> (moved forward to a character boundary) with at most <paramref name="length"/> bytes.
    /// <paramref name="buffer"/> holds the file from <paramref name="offset"/>: <c>length + <see cref="Lookahead"/></c> bytes or up to the end.
    /// Null if the tramo is not text.
    /// </summary>
    public TextSlice? Slice(ReadOnlySpan<byte> buffer, long offset, int length, long fileSize)
    {
        var start = (int)Math.Clamp(BomLength - offset, 0, buffer.Length);
        // At the first character of the file there is nothing before to be the other half of it: what looks cut there is malformed.
        var midFile = offset + start > BomLength;
        if (IsUtf16)
        {
            if (((offset + start - BomLength) & 1) != 0)
                start++;
            if (midFile && start + 1 < buffer.Length && char.IsLowSurrogate(Unit(buffer, start)))
                start += 2;
        }
        else if (midFile)
        {
            var skipped = 0;
            while (start < buffer.Length && IsContinuation(buffer[start]))
            {
                if (++skipped > Lookahead)
                    return null;
                start++;
            }
        }
        start = Math.Min(start, buffer.Length);

        var end = (int)Math.Min(buffer.Length, (long)start + length);
        if (offset + end < fileSize)
        {
            if (IsUtf16)
            {
                end -= (end - start) & 1;
                if (end - start >= 2 && char.IsHighSurrogate(Unit(buffer, end - 2)))
                    end -= 2;
            }
            else
                end = start + CompleteUtf8Length(buffer[start..end]);
        }

        var text = Decode(buffer[start..end]);
        return text is null ? null : new TextSlice(text, offset + start, offset + end);
    }

    private string? Decode(ReadOnlySpan<byte> bytes)
    {
        if (IsUtf16 ? (bytes.Length & 1) != 0 : bytes.Contains((byte)0))
            return null;
        try
        {
            return _encoding.GetString(bytes);
        }
        catch (ArgumentException) // DecoderFallbackException
        {
            return null;
        }
    }

    private char Unit(ReadOnlySpan<byte> buffer, int index) =>
        Name == "utf-16le" ? (char)(buffer[index] | buffer[index + 1] << 8) : (char)(buffer[index] << 8 | buffer[index + 1]);

    private static bool IsContinuation(byte value) => (value & 0xC0) == 0x80;

    /// <summary>The length without a multibyte sequence that the cut left incomplete at the end.</summary>
    private static int CompleteUtf8Length(ReadOnlySpan<byte> bytes)
    {
        for (var lead = bytes.Length - 1; lead >= 0 && lead >= bytes.Length - 4; lead--)
        {
            if (IsContinuation(bytes[lead]))
                continue;
            var expected = bytes[lead] switch { >= 0xF0 => 4, >= 0xE0 => 3, >= 0xC0 => 2, _ => 1 };
            return lead + expected > bytes.Length ? lead : bytes.Length;
        }
        return bytes.Length;
    }
}
