using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Settings.Contracts;
using static DeviceCloud.Settings.Contracts.CatalogDefinitions;
using Ranges = DeviceCloud.Backup.Application.Settings.BackupBusinessRanges;

namespace DeviceCloud.Backup.Infrastructure.Settings;

/// <summary>The business settings of Backup in the catalog (settings.md 2).</summary>
public sealed class BackupSettingCatalog : ISettingCatalogContribution
{
    private const string Module = "Backup";
    private static readonly BackupSettingsSnapshot D = new();

    public IReadOnlyList<SettingDefinition> Definitions { get; } =
    [
        Integer(Module, "MassDeletionMaxFiles", D.MassDeletionMaxFiles, Ranges.MassDeletionMaxFiles.Min, Ranges.MassDeletionMaxFiles.Max),
        Percent(Module, "MassDeletionMaxPercent", D.MassDeletionMaxPercent, Ranges.MassDeletionMaxPercent.Min, Ranges.MassDeletionMaxPercent.Max),
        Integer(Module, "MassDeletionMinSourceFiles", D.MassDeletionMinSourceFiles, Ranges.MassDeletionMinSourceFiles.Min, Ranges.MassDeletionMinSourceFiles.Max),
    ];
}
