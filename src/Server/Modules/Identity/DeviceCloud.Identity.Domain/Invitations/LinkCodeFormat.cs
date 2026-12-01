using System.Security.Cryptography;
using System.Text;

namespace DeviceCloud.Identity.Domain;

/// <summary>
/// Format of the Device link code: 8 symbols of Crockford base32 shown as <c>XXXX-XXXX</c>. What is typed is normalized
/// (uppercase, no separators, <c>O</c> as <c>0</c>, <c>I</c> and <c>L</c> as <c>1</c>) and only its SHA-256 digest is stored.
/// </summary>
public static class LinkCodeFormat
{
    public const int Length = 8;

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>A random code of <see cref="Length"/> symbols, normalized (no hyphen).</summary>
    public static string Generate()
    {
        var builder = new StringBuilder(Length);
        for (var i = 0; i < Length; i++)
            builder.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        return builder.ToString();
    }

    /// <summary>The user-facing text <c>XXXX-XXXX</c> of a normalized code.</summary>
    public static string Display(string normalized) => $"{normalized[..4]}-{normalized[4..]}";

    /// <summary>The normalized code, or <c>null</c> when the text cannot be a code this server issued.</summary>
    public static string? Normalize(string? typed)
    {
        if (typed is null) return null;
        var builder = new StringBuilder(Length);
        foreach (var raw in typed)
        {
            if (char.IsWhiteSpace(raw) || raw == '-') continue;
            var c = char.ToUpperInvariant(raw);
            c = c switch { 'O' => '0', 'I' or 'L' => '1', _ => c };
            if (!Alphabet.Contains(c)) return null;
            if (builder.Length == Length) return null;
            builder.Append(c);
        }
        return builder.Length == Length ? builder.ToString() : null;
    }

    /// <summary>Digest of a normalized code.</summary>
    public static SecretHash Hash(string normalized) =>
        SecretHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
}
