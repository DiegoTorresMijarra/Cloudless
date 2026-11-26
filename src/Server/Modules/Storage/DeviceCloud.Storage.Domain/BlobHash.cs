namespace DeviceCloud.Storage.Domain;

/// <summary>SHA-256 of a Blob's content, as 64 lowercase hexadecimal characters (ADR-0004).</summary>
public readonly record struct BlobHash
{
    public const int HexLength = 64;

    public string Value { get; }

    public BlobHash(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!IsValid(value))
            throw new ArgumentException($"A BlobHash is {HexLength} lowercase hexadecimal characters.", nameof(value));
        Value = value;
    }

    public static bool TryParse(string? value, out BlobHash hash)
    {
        if (value is not null && IsValid(value))
        {
            hash = new BlobHash(value);
            return true;
        }

        hash = default;
        return false;
    }

    public static BlobHash FromBytes(ReadOnlySpan<byte> sha256) =>
        sha256.Length == HexLength / 2
            ? new BlobHash(Convert.ToHexStringLower(sha256))
            : throw new ArgumentException("A SHA-256 digest is 32 bytes.", nameof(sha256));

    /// <summary>Physical key of the Blob in the engine: <c>blobs/{hash[0..2]}/{hash[2..4]}/{hash}</c> (architecture, section 3).</summary>
    public string ToObjectKey()
    {
        var value = RequireValue();
        return $"blobs/{value[..2]}/{value[2..4]}/{value}";
    }

    public override string ToString() => RequireValue();

    private string RequireValue() =>
        Value ?? throw new InvalidOperationException("default(BlobHash) is not a valid hash: build it with the constructor, TryParse or FromBytes.");

    private static bool IsValid(string value) =>
        value.Length == HexLength && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
}
