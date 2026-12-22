using DeviceCloud.Settings.Contracts;

namespace DeviceCloud.Ingest.Infrastructure.Settings;

/// <summary>The business settings of Ingest in the catalog (settings.md 2).</summary>
public sealed class IngestSettingCatalog : ISettingCatalogContribution
{
    public IReadOnlyList<SettingDefinition> Definitions { get; } = [];
}

/// <summary>Cross rules of the Ingest settings (settings.md 2).</summary>
public sealed class IngestSettingRules : ISettingRuleContribution
{
    public IReadOnlyList<SettingRuleViolation> Check(ISettingsSnapshot proposed) => [];
}
