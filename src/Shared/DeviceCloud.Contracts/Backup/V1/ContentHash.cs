namespace DeviceCloud.Contracts.Backup.V1;

/// <summary>Protocol content hash: <c>sha256:</c> followed by 64 lowercase hex digits.</summary>
public readonly record struct ContentHash
{
    public const string Prefix = "sha256:";
    public const int HexLength = 64;

    private ContentHash(string hex) => Hex = hex;

    /// <summary>The 64 lowercase hex digits, or null for the default value.</summary>
    public string? Hex { get; }

    public static ContentHash FromBytes(ReadOnlySpan<byte> sha256) => default;

    public byte[] ToBytes() => [];

    public static bool TryParse(string? text, out ContentHash hash)
    {
        hash = default;
        return false;
    }

    public override string ToString() => string.Empty;
}
