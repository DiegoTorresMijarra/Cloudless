namespace DeviceCloud.Settings.Contracts;

/// <summary>Type of a business setting (settings.md 4.1).</summary>
public enum SettingKind
{
    Integer,
    Bytes,
    Duration,
    Boolean,
    Percent,
    Composite,
}

/// <summary>One field of a <see cref="SettingKind.Composite"/> setting. Fields are scalar.</summary>
public sealed record SettingFieldDefinition(string Name, SettingKind Kind, string? MinValueJson, string? MaxValueJson, bool Nullable);

/// <summary>A business setting of a module. <see cref="Key"/> is also the configuration path that seeds it.</summary>
public sealed record SettingDefinition(
    string Key,
    string Module,
    SettingKind Kind,
    string DefaultValueJson,
    string? MinValueJson,
    string? MaxValueJson,
    bool Nullable,
    IReadOnlyList<SettingFieldDefinition>? Fields);

/// <summary>Each module contributes its business settings; implemented in its Infrastructure and registered in DI.</summary>
public interface ISettingCatalogContribution
{
    IReadOnlyList<SettingDefinition> Definitions { get; }
}

/// <summary>A broken rule between settings. <see cref="Keys"/> are all the settings the rule involves (settings.md 7.1).</summary>
public sealed record SettingRuleViolation(string Rule, string Message, IReadOnlyList<string> Keys);

/// <summary>Rules between settings of a module (for example <c>MaxPatchBytes &lt;= MaxFileBytes</c>).</summary>
public interface ISettingRuleContribution
{
    IReadOnlyList<SettingRuleViolation> Check(ISettingsSnapshot proposed);
}
