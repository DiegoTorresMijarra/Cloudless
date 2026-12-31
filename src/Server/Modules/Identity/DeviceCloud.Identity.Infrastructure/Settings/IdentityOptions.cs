using DeviceCloud.Settings.Contracts;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Infrastructure.Passwords;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Identity.Infrastructure.Settings;

/// <summary>
/// The <c>Identity</c> section of the configuration (environment variables <c>Identity__...</c>, Q17). Defaults are those of
/// identity.md section 8; the Host binds it and the module validates it at startup (issue 0019).
/// </summary>
public sealed class IdentityOptions
{
    public const string SectionName = "Identity";

    public TimeSpan AccessTokenLifetime { get; set; } = new IdentitySettingsSnapshot().AccessTokenLifetime;
    public TimeSpan PwaRefreshLifetime { get; set; } = new IdentitySettingsSnapshot().PwaRefreshLifetime;
    public TimeSpan DeviceRefreshLifetime { get; set; } = new IdentitySettingsSnapshot().DeviceRefreshLifetime;
    public TimeSpan RefreshReuseLeeway { get; set; } = new IdentitySettingsSnapshot().RefreshReuseLeeway;
    public TimeSpan DeviceRefreshReuseLeeway { get; set; } = new IdentitySettingsSnapshot().DeviceRefreshReuseLeeway;
    public TimeSpan DeviceLinkCodeLifetime { get; set; } = new IdentitySettingsSnapshot().DeviceLinkCodeLifetime;
    public TimeSpan InvitationLifetime { get; set; } = new IdentitySettingsSnapshot().InvitationLifetime;

    /// <summary>Only here so that an attempt to change it is detected and rejected: the threshold is fixed.</summary>
    public int LockoutThreshold { get; set; } = IdentitySettingsSnapshot.FixedLockoutThreshold;

    public TimeSpan LockoutDuration { get; set; } = new IdentitySettingsSnapshot().LockoutDuration;
    public LockoutScope LockoutScope { get; set; } = LockoutScope.Account;
    public int AccountLockoutThresholdInternet { get; set; } = new IdentitySettingsSnapshot().AccountLockoutThresholdInternet;
    public TimeSpan ApiTokenMaxLifetime { get; set; } = new IdentitySettingsSnapshot().ApiTokenMaxLifetime;

    public int ClientGrantMaxNodes { get; set; } = new IdentitySettingsSnapshot().ClientGrantMaxNodes;
    public int RateLimitPerMinute { get; set; } = new IdentitySettingsSnapshot().RateLimitPerMinute;
    public string[] PublicUrls { get; set; } = [];
    public ReauthenticationOptions Reauthentication { get; set; } = new();

    /// <summary>Argon2id parameters. Read once at startup by the hasher (not hot-reloaded).</summary>
    public Argon2Options Argon2 { get; set; } = new();

    public IdentitySettingsSnapshot ToSnapshot() => new()
    {
        AccessTokenLifetime = AccessTokenLifetime,
        PwaRefreshLifetime = PwaRefreshLifetime,
        DeviceRefreshLifetime = DeviceRefreshLifetime,
        RefreshReuseLeeway = RefreshReuseLeeway,
        DeviceRefreshReuseLeeway = DeviceRefreshReuseLeeway,
        DeviceLinkCodeLifetime = DeviceLinkCodeLifetime,
        InvitationLifetime = InvitationLifetime,
        LockoutThreshold = LockoutThreshold,
        LockoutDuration = LockoutDuration,
        LockoutScope = LockoutScope,
        AccountLockoutThresholdInternet = AccountLockoutThresholdInternet,
        ApiTokenMaxLifetime = ApiTokenMaxLifetime,
        ClientGrantMaxNodes = ClientGrantMaxNodes,
        RateLimitPerMinute = RateLimitPerMinute,
        PublicUrls = [.. PublicUrls ?? []],
        ReauthenticationProofLifetime = Reauthentication.ProofLifetime,
    };
}

/// <summary><c>Identity:Reauthentication</c> (identity.md 15.7).</summary>
public sealed class ReauthenticationOptions
{
    public TimeSpan ProofLifetime { get; set; } = new IdentitySettingsSnapshot().ReauthenticationProofLifetime;
}

/// <summary>Range validation at startup; every failure names the setting as <c>Identity:Name</c>.</summary>
public sealed class IdentityOptionsValidator(IServiceProviderIsService? services = null) : IValidateOptions<IdentityOptions>
{
    // Argon2id: lower bounds are the OWASP minimum (19 MiB, t = 2, p = 1); upper bounds are a local decision.
    public const int MinMemoryKiB = 19456, MaxMemoryKiB = 1024 * 1024;
    public const int MinIterations = 2, MaxIterations = 10;
    public const int MinParallelism = 1, MaxParallelism = 16;

    public ValidateOptionsResult Validate(string? name, IdentityOptions options)
    {
        var errors = new List<string>(IdentitySettingsValidator.Validate(options.ToSnapshot(), includeBusiness: services?.IsService(typeof(ISettingsReader)) != true));
        if (options.ClientGrantMaxNodes is < 1 or > 500)
            errors.Add($"Identity:ClientGrantMaxNodes must be between 1 and 500 (got {options.ClientGrantMaxNodes}).");
        Check(errors, "MemoryKiB", options.Argon2.MemoryKiB, MinMemoryKiB, MaxMemoryKiB);
        Check(errors, "Iterations", options.Argon2.Iterations, MinIterations, MaxIterations);
        Check(errors, "Parallelism", options.Argon2.Parallelism, MinParallelism, MaxParallelism);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static void Check(List<string> errors, string name, int value, int min, int max)
    {
        if (value < min || value > max)
            errors.Add($"Identity:Argon2:{name} must be between {min} and {max} (got {value}).");
    }
}

/// <summary>Adapter of <see cref="IIdentitySettings"/>: business values from Settings, the rest from <see cref="IOptionsMonitor{TOptions}"/>.</summary>
public sealed class IdentitySettings(IOptionsMonitor<IdentityOptions> options, ISettingsReader? business = null) : IIdentitySettings
{
    private readonly BusinessSettingsCache<IdentityOptions, IdentitySettingsSnapshot> _cache = new(business, o => o.ToSnapshot(), Overlay);

    public IdentitySettingsSnapshot Current => _cache.Get(options.CurrentValue);

    private static IdentitySettingsSnapshot Overlay(IdentitySettingsSnapshot s, ISettingsSnapshot b) => s with
    {
        LockoutDuration = b.GetDuration("Identity:LockoutDuration"),
        AccountLockoutThresholdInternet = b.GetInt32("Identity:AccountLockoutThresholdInternet"),
    };
}
