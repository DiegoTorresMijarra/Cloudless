using DeviceCloud.Settings.Contracts;

namespace DeviceCloud.Mcp;

/// <summary>The business settings of the adapter (ADR-0029).</summary>
public sealed class McpSettingCatalog : ISettingCatalogContribution
{
    public const string EnabledKey = "Mcp:Enabled";

    public IReadOnlyList<SettingDefinition> Definitions { get; } =
        [new(EnabledKey, "Mcp", SettingKind.Boolean, "true", null, null, false, null)];
}
