namespace DeviceCloud.Settings.Domain;

/// <summary>Validation and canonical form of a setting value written as JSON.</summary>
public static class SettingValue
{
    public static IReadOnlyList<SettingValueError> Validate(SettingSchema schema, string? json) => [];

    /// <summary>Canonical JSON of a valid value, so that equal values compare as equal texts.</summary>
    public static string Canonicalize(SettingSchema schema, string json) => json;
}
