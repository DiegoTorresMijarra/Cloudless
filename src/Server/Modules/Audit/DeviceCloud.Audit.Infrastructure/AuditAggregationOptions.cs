using DeviceCloud.Audit.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Audit.Infrastructure;

/// <summary>The <c>Audit</c> section of the configuration (<c>Audit__...</c>): aggregation windows of authorization.md 8.3 and 9.</summary>
public sealed class AuditAggregationOptions
{
    public const string SectionName = "Audit";

    public TimeSpan DenialAggregationWindow { get; set; } = AuditAggregationSettings.DefaultDenialWindow;
    public TimeSpan PrivilegedAccessAggregationWindow { get; set; } = AuditAggregationSettings.DefaultPrivilegedAccessWindow;

    public AuditAggregationSettings ToSettings() => new(DenialAggregationWindow, PrivilegedAccessAggregationWindow);
}

public sealed class AuditAggregationOptionsValidator : IValidateOptions<AuditAggregationOptions>
{
    public ValidateOptionsResult Validate(string? name, AuditAggregationOptions options)
    {
        var errors = options.ToSettings().Validate();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

public static class AuditSettingsExtensions
{
    /// <summary>
    /// Registers the aggregation windows, validated when the Host starts so a value out of range stops it with a message that names the setting.
    /// Needs no database; idempotent.
    /// </summary>
    public static IServiceCollection AddAuditSettings(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(IValidateOptions<AuditAggregationOptions>)))
            return services;
        services.AddSingleton<IValidateOptions<AuditAggregationOptions>, AuditAggregationOptionsValidator>();
        services.AddOptions<AuditAggregationOptions>().ValidateOnStart();
        return services;
    }
}
