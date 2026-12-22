using DeviceCloud.Settings.Contracts;

namespace DeviceCloud.Identity.Infrastructure.Settings;

/// <summary>The business settings of Identity in the catalog (settings.md 2).</summary>
public sealed class IdentitySettingCatalog : ISettingCatalogContribution
{
    public IReadOnlyList<SettingDefinition> Definitions { get; } = [];
}
