using DeviceCloud.Settings.Contracts;
using DeviceCloud.Settings.Domain;

namespace DeviceCloud.Settings.Application;

/// <summary>A catalog entry: the public definition, its domain schema and the canonical default.</summary>
public sealed record CatalogEntry(SettingDefinition Definition, SettingSchema Schema, string DefaultJson);

/// <summary>The settings and rules contributed by every module. Two definitions with the same key are a programming error.</summary>
public sealed class SettingCatalog
{
    public SettingCatalog(IEnumerable<ISettingCatalogContribution> contributions, IEnumerable<ISettingRuleContribution> rules)
    {
    }

    public IReadOnlyList<CatalogEntry> Entries { get; } = [];

    public IReadOnlyList<ISettingRuleContribution> Rules { get; } = [];
}
