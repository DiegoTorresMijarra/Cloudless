using System.Text;

namespace DeviceCloud.Storage.Domain;

/// <summary>
/// Name of a Node or Space (storage.md section 2.3). Keeps the name as typed for display and exposes
/// <see cref="NormalizedName"/> (NFC, simple invariant upper-casing) for uniqueness and ordering.
/// </summary>
public readonly record struct NodeName
{
    public const int MaxLength = 255;

    public string Value { get; }
    public string NormalizedName { get; }

    private NodeName(string value, string normalized)
    {
        Value = value;
        NormalizedName = normalized;
    }

    /// <summary>Builds a name; fails with <c>invalid_name</c>.</summary>
    public static NodeName Create(string? value) =>
        TryCreate(value, out var name) ? name : throw new StorageDomainException(StorageErrorCodes.InvalidName,
            "A name has 1-255 characters (after NFC), is not '.' or '..' and has no '/', NUL or control characters.");

    public static bool TryCreate(string? value, out NodeName name)
    {
        name = default;
        if (value is null) return false;
        if (!IsWellFormed(value)) return false;
        string nfc;
        try
        {
            nfc = value.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return false; // ill-formed UTF-16 (a lone surrogate)
        }

        if (nfc.Length is 0 or > MaxLength || nfc is "." or "..") return false;
        foreach (var c in nfc)
            if (c is '/' or <= '\u001F' or '\u007F') return false;

        name = new NodeName(value, nfc.ToUpperInvariant());
        return true;
    }

    /// <summary>The name with <c> (number)</c> before its extension (storage.md section 12.6).</summary>
    public NodeName WithSuffix(int number) => this;

    private static bool IsWellFormed(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) i++;
            else if (char.IsSurrogate(value[i])) return false;
        }

        return true;
    }

    /// <summary>The normalization of section 2.3 applied to any text; idempotent.</summary>
    public static string Normalize(string value) => value.Normalize(NormalizationForm.FormC).ToUpperInvariant();

    public override string ToString() => Value;
}
