using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using DeviceCloud.Settings.Application.Ports;
using DeviceCloud.Settings.Contracts;
using Microsoft.Extensions.Configuration;

namespace DeviceCloud.Settings.Infrastructure;

/// <summary>Reads <see cref="IConfiguration"/> with the key of the catalog.</summary>
public sealed class ConfigurationSettingsSource(IConfiguration configuration) : ISettingsConfigurationSource
{
    public string? GetConfiguredJson(SettingDefinition definition) =>
        definition.Kind == SettingKind.Composite
            ? Composite(definition)
            : configuration[definition.Key] is { } text ? Scalar(definition.Kind, definition.Nullable, text) : null;

    // Each field has its own key (Key:Field); the ones absent keep the default of the catalog.
    private string? Composite(SettingDefinition definition)
    {
        var fields = definition.Fields ?? [];
        var configured = fields
            .Select(f => (Field: f, Text: configuration[$"{definition.Key}:{f.Name}"]))
            .Where(x => x.Text is not null)
            .ToDictionary(x => x.Field.Name, x => Scalar(x.Field.Kind, x.Field.Nullable, x.Text!), StringComparer.Ordinal);
        if (configured.Count == 0)
            return null;

        var defaults = JsonNode.Parse(definition.DefaultValueJson) as JsonObject;
        var value = new JsonObject();
        foreach (var field in fields)
            value[field.Name] = configured.TryGetValue(field.Name, out var json) ? JsonNode.Parse(json) : defaults?[field.Name]?.DeepClone();
        return value.ToJsonString();
    }

    // A text that cannot be converted stays as a JSON string, so that the validation rejects it naming the key.
    private static string Scalar(SettingKind kind, bool nullable, string text)
    {
        var trimmed = text.Trim();
        if (nullable && (trimmed.Length == 0 || trimmed.Equals("null", StringComparison.OrdinalIgnoreCase)))
            return "null";
        return kind switch
        {
            SettingKind.Boolean when bool.TryParse(trimmed, out var flag) => flag ? "true" : "false",
            SettingKind.Integer or SettingKind.Bytes or SettingKind.Percent
                when long.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) =>
                number.ToString(CultureInfo.InvariantCulture),
            // The same TimeSpan format the options binder accepted until E4, or ISO 8601.
            SettingKind.Duration when TimeSpan.TryParse(trimmed, CultureInfo.InvariantCulture, out var span) =>
                JsonSerializer.Serialize(XmlConvert.ToString(span)),
            _ => JsonSerializer.Serialize(trimmed),
        };
    }
}
