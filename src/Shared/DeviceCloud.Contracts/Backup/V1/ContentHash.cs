namespace DeviceCloud.Contracts.Backup.V1;

/// <summary>Protocol content hash: <c>sha256:</c> followed by 64 lowercase hex digits.</summary>
public readonly record struct ContentHash
{
    public const string Prefix = "sha256:";
    public const int HexLength = 64;

    private ContentHash(string hex) => Hex = hex;

    /// <summary>The 64 lowercase hex digits, or null for the default value.</summary>
    public string? Hex { get; }

    public static ContentHash FromBytes(ReadOnlySpan<byte> sha256)
    {
        if (sha256.Length != HexLength / 2)
            throw new ArgumentException("A SHA-256 hash has 32 bytes.", nameof(sha256));
        return new ContentHash(Convert.ToHexStringLower(sha256));
    }

    public byte[] ToBytes() => Hex is null ? [] : Convert.FromHexString(Hex);

    /// <summary>Strict parse: exact lowercase prefix, exactly 64 lowercase hex digits. Anything else is <c>invalid_hash</c>.</summary>
    public static bool TryParse(string? text, out ContentHash hash)
    {
        hash = default;
        if (text is null || text.Length != Prefix.Length + HexLength || !text.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        foreach (var c in text.AsSpan(Prefix.Length))
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
                return false;
        hash = new ContentHash(text[Prefix.Length..]);
        return true;
    }

    public override string ToString() => Hex is null ? string.Empty : Prefix + Hex;
}
