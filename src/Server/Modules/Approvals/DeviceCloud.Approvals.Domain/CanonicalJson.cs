using System.Text.Json;

namespace DeviceCloud.Approvals.Domain;

/// <summary>JSON that has no unambiguous canonical form, so it cannot identify what is approved.</summary>
public sealed class CanonicalJsonException(string message) : Exception(message);

public static class CanonicalJson
{
    public static string Canonicalize(JsonElement value) => value.GetRawText();

    public static string Canonicalize(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Canonicalize(document.RootElement);
    }

    public static string Hash(string canonicalJson) => "";
}
