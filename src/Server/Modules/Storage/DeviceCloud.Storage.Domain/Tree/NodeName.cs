using System.Globalization;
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

    /// <summary>
    /// The name with <c> (number)</c> before its extension (storage.md section 12.6), in NFC and at most <see cref="MaxLength"/> characters: the
    /// base is cut, never inside a surrogate pair. An extension that would leave no room for the base is treated as part of it.
    /// </summary>
    public NodeName WithSuffix(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        var nfc = Value.Normalize(NormalizationForm.FormC);
        var suffix = string.Create(CultureInfo.InvariantCulture, $" ({number})");
        var dot = nfc.LastIndexOf('.');
        var extension = dot > 0 && dot < nfc.Length - 1 ? nfc[dot..] : "";
        if (extension.Length + suffix.Length >= MaxLength) extension = "";
        var stem = nfc[..^extension.Length];
        var room = MaxLength - suffix.Length - extension.Length;
        if (stem.Length > room)
            stem = stem[..(char.IsHighSurrogate(stem[room - 1]) ? room - 1 : room)];
        return Create(stem + suffix + extension);
    }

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
