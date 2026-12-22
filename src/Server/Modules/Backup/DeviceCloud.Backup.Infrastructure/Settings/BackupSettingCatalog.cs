using DeviceCloud.Settings.Contracts;

namespace DeviceCloud.Backup.Infrastructure.Settings;

/// <summary>The business settings of Backup in the catalog (settings.md 2).</summary>
public sealed class BackupSettingCatalog : ISettingCatalogContribution
{
    public IReadOnlyList<SettingDefinition> Definitions { get; } = [];
}
