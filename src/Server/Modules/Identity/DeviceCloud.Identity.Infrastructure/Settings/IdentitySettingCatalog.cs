using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Settings.Contracts;
using static DeviceCloud.Settings.Contracts.CatalogDefinitions;
using Ranges = DeviceCloud.Identity.Application.Settings.IdentityBusinessRanges;

namespace DeviceCloud.Identity.Infrastructure.Settings;

/// <summary>The business settings of Identity in the catalog (settings.md 2).</summary>
public sealed class IdentitySettingCatalog : ISettingCatalogContribution
{
    private const string Module = "Identity";
    private static readonly IdentitySettingsSnapshot D = new();

    public IReadOnlyList<SettingDefinition> Definitions { get; } =
    [
        Duration(Module, "LockoutDuration", D.LockoutDuration, Ranges.LockoutDuration.Min, Ranges.LockoutDuration.Max),
        Integer(Module, "AccountLockoutThresholdInternet", D.AccountLockoutThresholdInternet,
            Ranges.AccountLockoutThresholdInternet.Min, Ranges.AccountLockoutThresholdInternet.Max),
    ];
}
