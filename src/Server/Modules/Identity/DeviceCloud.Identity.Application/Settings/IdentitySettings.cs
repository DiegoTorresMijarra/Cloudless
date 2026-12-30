namespace DeviceCloud.Identity.Application.Settings;

/// <summary>How failed logins are counted (identity.md section 8, Q32 and issue 0073).</summary>
public enum LockoutScope
{
    Account,
    AccountAndSourceAddress,
}

/// <summary>
/// Immutable view of the Identity settings (identity.md section 8). The defaults are the documented ones; use cases
/// read <see cref="IIdentitySettings.Current"/> every time, so a change affects new issuances and not tokens already issued.
/// </summary>
public sealed record IdentitySettingsSnapshot
{
    public TimeSpan AccessTokenLifetime { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan PwaRefreshLifetime { get; init; } = TimeSpan.FromDays(30);
    public TimeSpan DeviceRefreshLifetime { get; init; } = TimeSpan.FromDays(180);

    /// <summary>Reuse grace for <c>Pwa</c> and <c>OAuthClient</c> Sessions (Q33).</summary>
    public TimeSpan RefreshReuseLeeway { get; init; } = TimeSpan.Zero;

    /// <summary>Reuse grace for <c>Device</c> Sessions only (Q33; the figure is reviewed with spike S3).</summary>
    public TimeSpan DeviceRefreshReuseLeeway { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan DeviceLinkCodeLifetime { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan InvitationLifetime { get; init; } = TimeSpan.FromHours(72);

    /// <summary>Fixed at <see cref="FixedLockoutThreshold"/>: it is not configurable (decision of the user).</summary>
    public int LockoutThreshold { get; init; } = FixedLockoutThreshold;

    public TimeSpan LockoutDuration { get; init; } = TimeSpan.FromMinutes(15);
    public LockoutScope LockoutScope { get; init; } = LockoutScope.Account;
    public int AccountLockoutThresholdInternet { get; init; } = 50;
    public TimeSpan ApiTokenMaxLifetime { get; init; } = TimeSpan.FromDays(365);

    public int ClientGrantMaxNodes { get; init; } = 50;

    /// <summary><c>Identity:Reauthentication:ProofLifetime</c> (identity.md 15.7).</summary>
    public TimeSpan ReauthenticationProofLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Requests per minute and source address for login, token, invitations and setup.</summary>
    public int RateLimitPerMinute { get; init; } = 10;

    /// <summary>Absolute URLs of the installation; the first one is the canonical URL used in generated links.</summary>
    public IReadOnlyList<string> PublicUrls { get; init; } = [];

    public const int FixedLockoutThreshold = 5;

    /// <summary>The canonical public URL without a trailing slash; only valid once the settings were validated.</summary>
    public string CanonicalPublicUrl => PublicUrls[0].TrimEnd('/');
}

/// <summary>Port: the Identity settings read from configuration (Q17).</summary>
public interface IIdentitySettings
{
    IdentitySettingsSnapshot Current { get; }
}

/// <summary>Ranges of the business settings of Identity (settings.md 2).</summary>
public static class IdentityBusinessRanges
{
    public static readonly (TimeSpan Min, TimeSpan Max) LockoutDuration = (TimeSpan.FromMinutes(1), TimeSpan.FromHours(24));
    public static readonly (int Min, int Max) AccountLockoutThresholdInternet = (20, 500);
}

/// <summary>Range validation of the settings. Messages name the setting as <c>Identity:Name</c> and give the allowed range.</summary>
public static class IdentitySettingsValidator
{
    /// <param name="includeBusiness">False when Settings holds the business values: it validates them itself (settings.md 7.1).</param>
    public static IReadOnlyList<string> Validate(IdentitySettingsSnapshot s, bool includeBusiness = true)
    {
        var errors = new List<string>();
        Range(errors, "AccessTokenLifetime", s.AccessTokenLifetime, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(60));
        Range(errors, "PwaRefreshLifetime", s.PwaRefreshLifetime, TimeSpan.FromDays(1), TimeSpan.FromDays(90));
        Range(errors, "DeviceRefreshLifetime", s.DeviceRefreshLifetime, TimeSpan.FromDays(7), TimeSpan.FromDays(730));
        Range(errors, "RefreshReuseLeeway", s.RefreshReuseLeeway, TimeSpan.Zero, TimeSpan.FromSeconds(30));
        Range(errors, "DeviceRefreshReuseLeeway", s.DeviceRefreshReuseLeeway, TimeSpan.Zero, TimeSpan.FromSeconds(60));
        Range(errors, "DeviceLinkCodeLifetime", s.DeviceLinkCodeLifetime, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(30));
        Range(errors, "InvitationLifetime", s.InvitationLifetime, TimeSpan.FromHours(1), TimeSpan.FromDays(14));
        Range(errors, "ApiTokenMaxLifetime", s.ApiTokenMaxLifetime, TimeSpan.FromDays(1), TimeSpan.FromDays(730));
        Range(errors, "Reauthentication:ProofLifetime", s.ReauthenticationProofLifetime, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(15));
        if (includeBusiness)
        {
            Range(errors, "LockoutDuration", s.LockoutDuration, IdentityBusinessRanges.LockoutDuration.Min, IdentityBusinessRanges.LockoutDuration.Max);
            Range(errors, "AccountLockoutThresholdInternet", s.AccountLockoutThresholdInternet,
                IdentityBusinessRanges.AccountLockoutThresholdInternet.Min, IdentityBusinessRanges.AccountLockoutThresholdInternet.Max);
        }
        Range(errors, "RateLimitPerMinute", s.RateLimitPerMinute, 1, 1000);

        if (s.LockoutThreshold != IdentitySettingsSnapshot.FixedLockoutThreshold)
            errors.Add($"Identity:LockoutThreshold is fixed at {IdentitySettingsSnapshot.FixedLockoutThreshold} and cannot be configured (got {s.LockoutThreshold}).");
        if (!Enum.IsDefined(s.LockoutScope))
            errors.Add($"Identity:LockoutScope must be {nameof(LockoutScope.Account)} or {nameof(LockoutScope.AccountAndSourceAddress)}.");

        if (s.PublicUrls is not { Count: > 0 })
            errors.Add("Identity:PublicUrls requires at least one absolute public URL (for example http://localhost:8080); set Identity__PublicUrls__0.");
        else
            for (var i = 0; i < s.PublicUrls.Count; i++)
                if (!IsAbsoluteHttpUrl(s.PublicUrls[i]))
                    errors.Add($"Identity:PublicUrls:{i} must be an absolute http or https URL (got a value that is not).");
        return errors;
    }

    private static bool IsAbsoluteHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host);

    private static void Range(List<string> errors, string name, TimeSpan value, TimeSpan min, TimeSpan max)
    {
        if (value < min || value > max)
            errors.Add($"Identity:{name} must be between {min} and {max} (got {value}).");
    }

    private static void Range(List<string> errors, string name, int value, int min, int max)
    {
        if (value < min || value > max)
            errors.Add($"Identity:{name} must be between {min} and {max} (got {value}).");
    }
}
