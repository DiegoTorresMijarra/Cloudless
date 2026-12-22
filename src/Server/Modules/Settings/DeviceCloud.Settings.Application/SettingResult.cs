using DeviceCloud.Settings.Contracts;

namespace DeviceCloud.Settings.Application;

/// <summary>A validation rule that a proposed value breaks.</summary>
public sealed record SettingRuleFailure(string Rule, string Message);

/// <summary>The outcome of a use case: a value, or an error code with its details.</summary>
/// <param name="Errors">The broken rules, with <c>invalid_setting_value</c>.</param>
/// <param name="CurrentJson">The value in force, with <c>setting_version_mismatch</c>.</param>
public sealed record SettingResult<T>(T? Value, string? Code, IReadOnlyList<SettingRuleFailure> Errors, string? CurrentJson)
    where T : class
{
    public bool IsOk => Code is null;

    public static SettingResult<T> Ok(T value) => new(value, null, [], null);

    public static SettingResult<T> Fail(string code) => new(null, code, [], null);

    public static SettingResult<T> Invalid(IReadOnlyList<SettingRuleFailure> errors) => new(null, SettingsErrorCodes.InvalidValue, errors, null);

    public static SettingResult<T> Stale(string currentJson) => new(null, SettingsErrorCodes.VersionMismatch, [], currentJson);
}
