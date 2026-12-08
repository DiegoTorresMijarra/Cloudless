using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Application.Settings;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Authorization.Infrastructure.Settings;

public sealed class AuthorizationTransactionRetryOptions
{
    public int MaxAttempts { get; set; } = 3;
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(50);
}

public sealed class AuthorizationMaintenanceOptions
{
    public TimeSpan ReconcileInterval { get; set; } = TimeSpan.FromDays(7);
}

/// <summary>The <c>Authorization</c> section of the configuration (environment variables <c>Authorization__...</c>); defaults of authorization.md 9.</summary>
public sealed class AuthorizationOptions
{
    public const string SectionName = "Authorization";

    public int MaxAcesPerNode { get; set; } = new AuthorizationSettingsSnapshot().MaxAcesPerNode;
    public int MaxConcurrentAclMutations { get; set; } = new AuthorizationSettingsSnapshot().MaxConcurrentAclMutations;
    public TimeSpan AclMutationQueueTimeout { get; set; } = new AuthorizationSettingsSnapshot().AclMutationQueueTimeout;
    public int AncestorRecheckAttempts { get; set; } = new AuthorizationSettingsSnapshot().AncestorRecheckAttempts;
    public AuthorizationTransactionRetryOptions TransactionRetry { get; set; } = new();
    public int SharedWithMePageMaxSize { get; set; } = new AuthorizationSettingsSnapshot().SharedWithMePageMaxSize;
    public AuthorizationMaintenanceOptions Maintenance { get; set; } = new();

    public AuthorizationSettingsSnapshot ToSnapshot() => new()
    {
        MaxAcesPerNode = MaxAcesPerNode,
        MaxConcurrentAclMutations = MaxConcurrentAclMutations,
        AclMutationQueueTimeout = AclMutationQueueTimeout,
        AncestorRecheckAttempts = AncestorRecheckAttempts,
        TransactionRetry = new(TransactionRetry.MaxAttempts, TransactionRetry.BaseDelay),
        SharedWithMePageMaxSize = SharedWithMePageMaxSize,
        MaintenanceReconcileInterval = Maintenance.ReconcileInterval,
    };
}

public sealed class AuthorizationOptionsValidator : IValidateOptions<AuthorizationOptions>
{
    public ValidateOptionsResult Validate(string? name, AuthorizationOptions options)
    {
        var errors = AuthorizationSettingsValidator.Validate(options.ToSnapshot());
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>Adapter of <see cref="IAuthorizationSettings"/> over <see cref="IOptionsMonitor{TOptions}"/>.</summary>
public sealed class AuthorizationSettings(IOptionsMonitor<AuthorizationOptions> options) : IAuthorizationSettings
{
    public AuthorizationSettingsSnapshot Current => options.CurrentValue.ToSnapshot();
}
