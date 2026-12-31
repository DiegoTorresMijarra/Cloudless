using System.Text.Json;

namespace DeviceCloud.Approvals.Contracts;

/// <summary>One text written by the AI, with the label the server gives it.</summary>
public sealed record AiTextEntry
{
    internal AiTextEntry(string label, string value) => (Label, Value) = (label, value);

    public string Label { get; }
    public string Value { get; }
}

/// <summary>
/// The texts written by the AI, shown apart from the ones of the server (approvals.md 10). It can only be built here, so every value is
/// sanitized with <see cref="DisplayText"/>.
/// </summary>
public sealed class AiText
{
    private const int MaxValue = 256;
    private const string StoredLabel = "Texto de la IA";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private AiText(IReadOnlyList<AiTextEntry> entries) => Entries = entries;

    public IReadOnlyList<AiTextEntry> Entries { get; }

    /// <summary>The entries with a value, in order; null when there is none.</summary>
    public static AiText? Of(params IEnumerable<(string Label, string? Value)> entries)
    {
        List<AiTextEntry> clean = [.. entries.Where(e => e.Value is not null)
            .Select(e => new AiTextEntry(DisplayText.Clean(e.Label), DisplayText.Clean(e.Value!, MaxValue)))];
        return clean.Count == 0 ? null : new AiText(clean);
    }

    /// <summary>What a stored request holds; the requests stored before as an object are read as entries, sanitized again.</summary>
    public static JsonElement? FromStored(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return root.Clone();
        var values = root.EnumerateObject()
            .SelectMany(p => p.Value.ValueKind == JsonValueKind.Array ? p.Value.EnumerateArray().ToArray() : [p.Value])
            .Where(v => v.ValueKind == JsonValueKind.String);
        return Of(values.Select(v => (StoredLabel, v.GetString())))?.ToJson();
    }

    public JsonElement ToJson() => JsonSerializer.SerializeToElement(Entries, Web);
}
