using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Settings.Application;

/// <summary>A setting after an edit or a reset.</summary>
public sealed record SettingChange(int Version, string ValueJson, string Source);

/// <summary>Changes the value of a setting (settings.md 7.2).</summary>
public sealed class UpdateSetting
{
    public Task<SettingResult<SettingChange>> ExecuteAsync(
        CurrentPrincipal principal, string key, string? valueJson, int? ifMatch, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(SettingResult<SettingChange>.Fail("not_implemented"));
}

/// <summary>Returns a setting to the configured value or, if there is none, to the default (settings.md 7.2).</summary>
public sealed class ResetSetting
{
    public Task<SettingResult<SettingChange>> ExecuteAsync(
        CurrentPrincipal principal, string key, int? ifMatch, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(SettingResult<SettingChange>.Fail("not_implemented"));
}
