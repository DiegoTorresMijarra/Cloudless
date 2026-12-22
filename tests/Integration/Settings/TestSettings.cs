using DeviceCloud.Settings.Contracts;

namespace DeviceCloud.Integration.Tests.Settings;

/// <summary>Test catalog registered by DI: the real settings of the modules arrive with issue 0138.</summary>
internal sealed class TestSettings : ISettingCatalogContribution
{
    public IReadOnlyList<SettingDefinition> Definitions { get; } =
    [
        Integer("Test:Limit", "10", "1", "100"),
        Integer("Test:Patch", "10", "1", "1000"),
        Integer("Test:File", "100", "1", "1000"),
    ];

    private static SettingDefinition Integer(string key, string @default, string min, string max) =>
        new(key, "Test", SettingKind.Integer, @default, min, max, Nullable: false, Fields: []);
}

internal sealed class TestPatchNotAboveFile : ISettingRuleContribution
{
    public IReadOnlyList<SettingRuleViolation> Check(ISettingsSnapshot snapshot) =>
        long.Parse(snapshot.GetJson("Test:Patch")) <= long.Parse(snapshot.GetJson("Test:File"))
            ? []
            : [new("Test:PatchNotAboveFile", "El parche no puede superar al fichero.", ["Test:Patch", "Test:File"])];
}
