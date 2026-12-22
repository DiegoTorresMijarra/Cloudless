using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Settings.Application;

public sealed record SettingSchemaView(string? MinJson, string? MaxJson, bool Nullable, string? Unit, IReadOnlyList<SettingFieldView>? Fields);

public sealed record SettingFieldView(string Name, string Kind, string? MinJson, string? MaxJson, bool Nullable, string? Unit);

public sealed record SettingAuthor(Guid Id, string UserName);

/// <summary>A setting as the superadmin sees it (settings.md 9).</summary>
public sealed record SettingView(
    string Key, string Module, string Kind, string ValueJson, string DefaultValueJson, string Source, string? ConfiguredValueJson,
    bool EnvDiffers, bool Invalid, DateTimeOffset UpdatedAt, SettingAuthor? UpdatedBy, int Version, SettingSchemaView Schema);

/// <summary>Lists the business settings of the catalog (settings.md 6).</summary>
public sealed class ListSettings
{
    public Task<SettingResult<IReadOnlyList<SettingView>>> ExecuteAsync(CurrentPrincipal principal, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(SettingResult<IReadOnlyList<SettingView>>.Fail("not_implemented"));
}
