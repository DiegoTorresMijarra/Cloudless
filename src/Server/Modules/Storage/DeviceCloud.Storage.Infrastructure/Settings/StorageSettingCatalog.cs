using System.Text.Json;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;
using static DeviceCloud.Settings.Contracts.CatalogDefinitions;
using Ranges = DeviceCloud.Storage.Application.Settings.StorageBusinessRanges;

namespace DeviceCloud.Storage.Infrastructure.Settings;

/// <summary>The business settings of Storage in the catalog (settings.md 2).</summary>
public sealed class StorageSettingCatalog : ISettingCatalogContribution
{
    private const string Module = "Storage";
    private static readonly StorageSettingsSnapshot D = new();

    public IReadOnlyList<SettingDefinition> Definitions { get; } =
    [
        new($"{Module}:DefaultVersioning", Module, SettingKind.Composite, JsonSerializer.Serialize(D.DefaultVersioning), null, null, Nullable: false,
        [
            new("Enabled", SettingKind.Boolean, null, null, false),
            new("MaxVersions", SettingKind.Integer, Json(VersioningPolicy.MinVersions), Json(VersioningPolicy.MaxVersionsLimit), true),
            new("MaxAgeDays", SettingKind.Integer, Json(VersioningPolicy.MinAgeDays), Json(VersioningPolicy.MaxAgeDaysLimit), true),
        ]),
        Integer(Module, "DefaultTrashDays", D.DefaultTrashDays, Space.MinTrashDays, Space.MaxTrashDays),
        OptionalBytes(Module, "DefaultUserQuotaBytes", D.DefaultUserQuotaBytes, Ranges.MinUserQuotaBytes),
        Bytes(Module, "Zip:MaxBytes", D.Zip.MaxBytes, Ranges.ZipMaxBytes.Min, Ranges.ZipMaxBytes.Max),
        Integer(Module, "Zip:MaxFiles", D.Zip.MaxFiles, Ranges.ZipMaxFiles.Min, Ranges.ZipMaxFiles.Max),
    ];
}
