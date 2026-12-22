namespace DeviceCloud.Settings.Domain;

public enum SettingValueType
{
    Integer,
    Bytes,
    Duration,
    Boolean,
    Percent,
    Composite,
}

/// <summary>Where the stored value of a setting comes from.</summary>
public enum SettingSource
{
    Default,
    Environment,
    Edited,
}

/// <summary>Type, range and nullability of a setting value (or of one field of a composite one).</summary>
public sealed record SettingSchema(
    SettingValueType Type,
    string? MinJson = null,
    string? MaxJson = null,
    bool Nullable = false,
    IReadOnlyList<SettingFieldSchema>? Fields = null);

public sealed record SettingFieldSchema(string Name, SettingSchema Schema);

/// <summary>Why a value is not valid. <see cref="Rule"/> is <c>type</c>, <c>range</c>, <c>nullable</c> or <c>fields</c>; the message is shown to the user.</summary>
public sealed record SettingValueError(string Rule, string Message, string? Field = null);
