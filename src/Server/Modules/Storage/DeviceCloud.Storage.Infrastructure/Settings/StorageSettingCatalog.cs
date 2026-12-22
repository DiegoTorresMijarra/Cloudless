using DeviceCloud.Settings.Contracts;

namespace DeviceCloud.Storage.Infrastructure.Settings;

/// <summary>The business settings of Storage in the catalog (settings.md 2).</summary>
public sealed class StorageSettingCatalog : ISettingCatalogContribution
{
    public IReadOnlyList<SettingDefinition> Definitions { get; } = [];
}
