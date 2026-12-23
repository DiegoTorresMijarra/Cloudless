using DeviceCloud.Ingest.Application;
using DeviceCloud.Settings.Contracts;
using static DeviceCloud.Settings.Contracts.CatalogDefinitions;
using Ranges = DeviceCloud.Ingest.Application.IngestBusinessRanges;

namespace DeviceCloud.Ingest.Infrastructure.Settings;

/// <summary>The business settings of Ingest in the catalog (settings.md 2).</summary>
public sealed class IngestSettingCatalog : ISettingCatalogContribution
{
    private const string Module = "Ingest";
    private static readonly IngestSettingsSnapshot D = new();

    public IReadOnlyList<SettingDefinition> Definitions { get; } =
    [
        Bytes(Module, "MaxFileBytes", D.MaxFileBytes, Ranges.MaxFileBytes.Min, Ranges.MaxFileBytes.Max),
        Bytes(Module, "MaxPatchBytes", D.MaxPatchBytes, Ranges.MaxPatchBytes.Min, Ranges.MaxPatchBytes.Max),
        Duration(Module, "UploadInactivityExpiry", D.UploadInactivityExpiry, Ranges.UploadInactivityExpiry.Min, Ranges.UploadInactivityExpiry.Max),
        Integer(Module, "MaxConcurrentPatchesPerDevice", D.MaxConcurrentPatchesPerDevice, Ranges.MaxConcurrentPatches.Min, Ranges.MaxConcurrentPatches.Max),
        Integer(Module, "MaxOpenUploadsPerDevice", D.MaxOpenUploadsPerDevice, Ranges.MaxOpenUploads.Min, Ranges.MaxOpenUploads.Max),
        Bytes(Module, "MaxStagedBytesPerDevice", D.MaxStagedBytesPerDevice, Ranges.MaxStagedBytes.Min, Ranges.MaxStagedBytes.Max),
        Integer(Module, "MaxConcurrentPatchesPerUser", D.MaxConcurrentPatchesPerUser, Ranges.MaxConcurrentPatches.Min, Ranges.MaxConcurrentPatches.Max),
        Integer(Module, "MaxOpenUploadsPerUser", D.MaxOpenUploadsPerUser, Ranges.MaxOpenUploads.Min, Ranges.MaxOpenUploads.Max),
        Bytes(Module, "MaxStagedBytesPerUser", D.MaxStagedBytesPerUser, Ranges.MaxStagedBytes.Min, Ranges.MaxStagedBytes.Max),
    ];
}

/// <summary>Cross rules of the Ingest settings (settings.md 2).</summary>
public sealed class IngestSettingRules : ISettingRuleContribution
{
    public IReadOnlyList<SettingRuleViolation> Check(ISettingsSnapshot proposed) =>
    [
        .. IngestCrossRules.Check(
                proposed.GetInt64("Ingest:MaxFileBytes"), proposed.GetInt64("Ingest:MaxPatchBytes"),
                proposed.GetInt64("Ingest:MaxStagedBytesPerDevice"), proposed.GetInt64("Ingest:MaxStagedBytesPerUser"))
            .Select(b => new SettingRuleViolation(b.Rule, b.Message, [$"Ingest:{b.Smaller}", $"Ingest:{b.Larger}"])),
    ];
}
