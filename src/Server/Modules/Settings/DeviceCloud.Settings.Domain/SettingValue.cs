using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace DeviceCloud.Settings.Domain;

/// <summary>Validation and canonical form of a setting value written as JSON.</summary>
public static class SettingValue
{
    public static IReadOnlyList<SettingValueError> Validate(SettingSchema schema, string? json)
    {
        using var document = Parse(json);
        if (document is null)
            return [TypeError(schema, null)];
        var errors = new List<SettingValueError>();
        Validate(schema, document.RootElement, null, errors);
        return errors;
    }

    /// <summary>Canonical JSON of a valid value, so that equal values compare as equal texts.</summary>
    public static string Canonicalize(SettingSchema schema, string json)
    {
        using var document = Parse(json) ?? throw new FormatException("The value is not JSON.");
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            Write(writer, schema, document.RootElement);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Allowed range as <c>min..max</c> (an open end is left empty); null if there is none.</summary>
    public static string? DescribeRange(SettingSchema schema)
    {
        var (min, max) = schema.Type switch
        {
            SettingValueType.Percent => (schema.MinJson ?? "0", schema.MaxJson ?? "100"),
            SettingValueType.Bytes => (schema.MinJson ?? "0", schema.MaxJson),
            _ => (schema.MinJson, schema.MaxJson),
        };
        return min is null && max is null ? null : $"{min?.Trim('"')}..{max?.Trim('"')}";
    }

    private static JsonDocument? Parse(string? json)
    {
        if (json is null)
            return null;
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Validate(SettingSchema schema, JsonElement value, string? field, List<SettingValueError> errors)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            if (!schema.Nullable)
                errors.Add(new("nullable", "El valor no puede quedar vacío.", field));
            return;
        }

        switch (schema.Type)
        {
            case SettingValueType.Boolean:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    errors.Add(TypeError(schema, field));
                return;

            case SettingValueType.Integer or SettingValueType.Bytes or SettingValueType.Percent:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number))
                    errors.Add(TypeError(schema, field));
                else if ((schema.Type != SettingValueType.Integer && number < 0)
                         || (schema.Type == SettingValueType.Percent && number > 100)
                         || (schema.MinJson is { } min && number < long.Parse(min, CultureInfo.InvariantCulture))
                         || (schema.MaxJson is { } max && number > long.Parse(max, CultureInfo.InvariantCulture)))
                    errors.Add(RangeError(schema, field));
                return;

            case SettingValueType.Duration:
                if (Duration(value) is not { } duration)
                    errors.Add(TypeError(schema, field));
                else if ((Bound(schema.MinJson) is { } from && duration < from) || (Bound(schema.MaxJson) is { } to && duration > to))
                    errors.Add(RangeError(schema, field));
                return;

            case SettingValueType.Composite:
                if (value.ValueKind != JsonValueKind.Object)
                {
                    errors.Add(TypeError(schema, field));
                    return;
                }

                var fields = schema.Fields ?? [];
                var names = value.EnumerateObject().Select(p => p.Name).ToList();
                if (names.Count != fields.Count || fields.Any(f => !names.Contains(f.Name, StringComparer.Ordinal)))
                {
                    errors.Add(new("fields", $"El valor debe tener exactamente los campos {string.Join(", ", fields.Select(f => f.Name))}.", field));
                    return;
                }

                foreach (var declared in fields)
                    Validate(declared.Schema, value.GetProperty(declared.Name), declared.Name, errors);
                return;

            default:
                throw new ArgumentOutOfRangeException(nameof(schema), schema.Type, "Unknown setting type.");
        }
    }

    private static SettingValueError TypeError(SettingSchema schema, string? field) => new("type", schema.Type switch
    {
        SettingValueType.Integer => "El valor debe ser un número entero.",
        SettingValueType.Bytes => "El valor debe ser un número entero de bytes.",
        SettingValueType.Percent => "El valor debe ser un porcentaje entero.",
        SettingValueType.Boolean => "El valor debe ser verdadero o falso.",
        SettingValueType.Duration => "El valor debe ser una duración ISO 8601 (por ejemplo PT15M o P7D).",
        _ => "El valor debe ser un objeto.",
    }, field);

    private static SettingValueError RangeError(SettingSchema schema, string? field) =>
        new("range", $"El valor debe estar en el rango {DescribeRange(schema)}.", field);

    // Years and months have no fixed length, so they are not accepted.
    private static TimeSpan? Duration(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return null;
        var text = value.GetString()!;
        var date = text.Split('T')[0];
        if (date.Contains('Y') || date.Contains('M'))
            return null;
        try
        {
            return XmlConvert.ToTimeSpan(text);
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            return null;
        }
    }

    private static TimeSpan? Bound(string? json) => json is null ? null : XmlConvert.ToTimeSpan(json.Trim('"'));

    private static void Write(Utf8JsonWriter writer, SettingSchema schema, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            writer.WriteNullValue();
            return;
        }

        switch (schema.Type)
        {
            case SettingValueType.Boolean:
                writer.WriteBooleanValue(value.GetBoolean());
                break;
            case SettingValueType.Duration:
                writer.WriteStringValue(XmlConvert.ToString(Duration(value) ?? throw new FormatException("The value is not a duration.")));
                break;
            case SettingValueType.Composite:
                writer.WriteStartObject();
                foreach (var field in schema.Fields ?? [])
                {
                    writer.WritePropertyName(field.Name);
                    Write(writer, field.Schema, value.GetProperty(field.Name));
                }

                writer.WriteEndObject();
                break;
            default:
                writer.WriteNumberValue(value.GetInt64());
                break;
        }
    }
}
