using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeviceCloud.Approvals.Domain;

/// <summary>JSON that has no unambiguous canonical form, so it cannot identify what is approved.</summary>
public sealed class CanonicalJsonException(string message) : Exception(message);

/// <summary>
/// The JSON Canonicalization Scheme of RFC 8785 and the hash built on it (approvals.md section 2.1). It is stricter than
/// the RFC where two different requests could end up with one hash: duplicate keys, lone surrogates and integers that an
/// IEEE 754 double would turn into another integer are rejected, and so is nesting beyond <see cref="MaxDepth"/>. U+0000 is rejected too, because <c>jsonb</c> cannot
/// store it.
/// </summary>
public static class CanonicalJson
{
    /// <summary>Arrays and objects inside one another; the limit that <see cref="JsonDocument"/> reads by default.</summary>
    public const int MaxDepth = 64;

    public static string Canonicalize(JsonElement value)
    {
        var output = new StringBuilder();
        Write(output, value, 0);
        return output.ToString();
    }

    public static string Canonicalize(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Canonicalize(document.RootElement);
    }

    /// <summary>SHA-256, in lowercase hexadecimal, of the UTF-8 bytes of an already canonical text.</summary>
    public static string Hash(string canonicalJson) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson)));

    private static void Write(StringBuilder output, JsonElement value, int depth)
    {
        if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array && ++depth > MaxDepth)
            throw new CanonicalJsonException("The JSON is nested too deeply.");

        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(output, value, depth);
                break;
            case JsonValueKind.Array:
                output.Append('[');
                var first = true;
                foreach (var item in value.EnumerateArray())
                {
                    if (!first) output.Append(',');
                    first = false;
                    Write(output, item, depth);
                }

                output.Append(']');
                break;
            case JsonValueKind.String:
                WriteString(output, Read(value.GetString));
                break;
            case JsonValueKind.Number:
                WriteNumber(output, value);
                break;
            case JsonValueKind.True:
                output.Append("true");
                break;
            case JsonValueKind.False:
                output.Append("false");
                break;
            case JsonValueKind.Null:
                output.Append("null");
                break;
            default:
                throw new CanonicalJsonException("There is no JSON value.");
        }
    }

    private static void WriteObject(StringBuilder output, JsonElement value, int depth)
    {
        var members = value.EnumerateObject()
            .Select(p => (Name: Read(() => p.Name), p.Value))
            .ToList();
        // RFC 8785 section 3.2.3: by UTF-16 code units, which is what an ordinal comparison does.
        members.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

        output.Append('{');
        for (var i = 0; i < members.Count; i++)
        {
            if (i > 0)
            {
                if (members[i].Name == members[i - 1].Name)
                    throw new CanonicalJsonException("An object repeats a key.");
                output.Append(',');
            }

            WriteString(output, members[i].Name);
            output.Append(':');
            Write(output, members[i].Value, depth);
        }

        output.Append('}');
    }

    // System.Text.Json throws InvalidOperationException when a string cannot be turned into UTF-16 (lone surrogates).
    private static string Read(Func<string?> read)
    {
        try
        {
            return read()!;
        }
        catch (InvalidOperationException)
        {
            throw new CanonicalJsonException("A string is not valid Unicode.");
        }
    }

    private static void WriteString(StringBuilder output, string value)
    {
        output.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsSurrogate(c))
            {
                if (!char.IsHighSurrogate(c) || i + 1 == value.Length || !char.IsLowSurrogate(value[i + 1]))
                    throw new CanonicalJsonException("A string is not valid Unicode.");
                output.Append(c).Append(value[++i]);
                continue;
            }

            switch (c)
            {
                case '\0':
                    throw new CanonicalJsonException("A string holds U+0000.");
                case '"': output.Append("\\\""); break;
                case '\\': output.Append("\\\\"); break;
                case '\b': output.Append("\\b"); break;
                case '\t': output.Append("\\t"); break;
                case '\n': output.Append("\\n"); break;
                case '\f': output.Append("\\f"); break;
                case '\r': output.Append("\\r"); break;
                case < ' ': output.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}"); break;
                default: output.Append(c); break;
            }
        }

        output.Append('"');
    }

    // RFC 8785 section 3.2.2.3: the Number::toString of ECMAScript over the IEEE 754 double.
    private static void WriteNumber(StringBuilder output, JsonElement value)
    {
        if (!value.TryGetDouble(out var number) || !double.IsFinite(number))
            throw new CanonicalJsonException("A number is out of range.");

        var start = output.Length;
        if (number == 0)
        {
            output.Append('0');
        }
        else
        {
            if (number < 0) output.Append('-');
            // "R" gives the shortest digits that round-trip, which are the ones ECMAScript uses.
            var (digits, exponent) = Decompose(Math.Abs(number).ToString("R", CultureInfo.InvariantCulture));
            var count = digits.Length;
            var point = count + (int)exponent;
            if (count <= point && point <= 21)
                output.Append(digits).Append('0', point - count);
            else if (0 < point && point <= 21)
                output.Append(digits.AsSpan(0, point)).Append('.').Append(digits.AsSpan(point));
            else if (-6 < point && point <= 0)
                output.Append("0.").Append('0', -point).Append(digits);
            else
            {
                output.Append(digits[0]);
                if (count > 1) output.Append('.').Append(digits.AsSpan(1));
                output.Append('e').Append(point > 0 ? '+' : '-').Append(Math.Abs(point - 1));
            }
        }

        var written = Decompose(output.ToString(start, output.Length - start).TrimStart('-'));
        var given = Decompose(value.GetRawText().TrimStart('-'));
        // A negative exponent means a fraction: those lose precision as the RFC says. An integer must stay the same one.
        if (given.Exponent >= 0 && given != written)
            throw new CanonicalJsonException("An integer cannot be represented exactly.");
    }

    // The unsigned decimal literal as digits without leading or trailing zeros times a power of ten; zero is ("", 0).
    private static (string Digits, long Exponent) Decompose(string literal)
    {
        var e = literal.IndexOfAny(['e', 'E']);
        var mantissa = e < 0 ? literal : literal[..e];
        long exponent = 0;
        if (e >= 0 && !long.TryParse(literal.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
            exponent = literal[e + 1] == '-' ? int.MinValue : int.MaxValue;

        var dot = mantissa.IndexOf('.');
        if (dot >= 0)
        {
            exponent -= mantissa.Length - dot - 1;
            mantissa = mantissa.Remove(dot, 1);
        }

        var digits = mantissa.TrimStart('0');
        var significant = digits.TrimEnd('0');
        return significant.Length == 0 ? ("", 0) : (significant, exponent + digits.Length - significant.Length);
    }
}
