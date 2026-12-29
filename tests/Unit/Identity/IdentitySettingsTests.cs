using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Infrastructure.Settings;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

public class IdentitySettingsValidatorTests
{
    private static IdentitySettingsSnapshot Valid => new() { PublicUrls = ["https://nube.example.org"] };

    private static IReadOnlyList<string> Errors(IdentitySettingsSnapshot s) => IdentitySettingsValidator.Validate(s);

    [Fact]
    public void Defaults_with_a_public_url_are_valid_and_match_the_documented_values()
    {
        var s = Valid;
        Assert.Empty(Errors(s));
        Assert.Equal(TimeSpan.FromMinutes(15), s.AccessTokenLifetime);
        Assert.Equal(TimeSpan.FromDays(30), s.PwaRefreshLifetime);
        Assert.Equal(TimeSpan.FromDays(180), s.DeviceRefreshLifetime);
        Assert.Equal(TimeSpan.Zero, s.RefreshReuseLeeway);
        Assert.Equal(TimeSpan.FromSeconds(10), s.DeviceRefreshReuseLeeway);
        Assert.Equal(TimeSpan.FromMinutes(10), s.DeviceLinkCodeLifetime);
        Assert.Equal(TimeSpan.FromHours(72), s.InvitationLifetime);
        Assert.Equal(5, s.LockoutThreshold);
        Assert.Equal(TimeSpan.FromMinutes(15), s.LockoutDuration);
        Assert.Equal(LockoutScope.Account, s.LockoutScope);
        Assert.Equal(50, s.AccountLockoutThresholdInternet);
        Assert.Equal(TimeSpan.FromDays(365), s.ApiTokenMaxLifetime);
        Assert.Equal(10, s.RateLimitPerMinute);
    }

    public static TheoryData<string, IdentitySettingsSnapshot> OutOfRange => new()
    {
        { "AccessTokenLifetime", Valid with { AccessTokenLifetime = TimeSpan.FromMinutes(4) } },
        { "AccessTokenLifetime", Valid with { AccessTokenLifetime = TimeSpan.FromHours(2) } },
        { "PwaRefreshLifetime", Valid with { PwaRefreshLifetime = TimeSpan.FromHours(1) } },
        { "PwaRefreshLifetime", Valid with { PwaRefreshLifetime = TimeSpan.FromDays(91) } },
        { "DeviceRefreshLifetime", Valid with { DeviceRefreshLifetime = TimeSpan.FromDays(6) } },
        { "DeviceRefreshLifetime", Valid with { DeviceRefreshLifetime = TimeSpan.FromDays(731) } },
        { "RefreshReuseLeeway", Valid with { RefreshReuseLeeway = TimeSpan.FromSeconds(-1) } },
        { "RefreshReuseLeeway", Valid with { RefreshReuseLeeway = TimeSpan.FromSeconds(31) } },
        { "DeviceRefreshReuseLeeway", Valid with { DeviceRefreshReuseLeeway = TimeSpan.FromSeconds(61) } },
        { "DeviceLinkCodeLifetime", Valid with { DeviceLinkCodeLifetime = TimeSpan.FromMinutes(1) } },
        { "DeviceLinkCodeLifetime", Valid with { DeviceLinkCodeLifetime = TimeSpan.FromMinutes(31) } },
        { "InvitationLifetime", Valid with { InvitationLifetime = TimeSpan.FromMinutes(59) } },
        { "InvitationLifetime", Valid with { InvitationLifetime = TimeSpan.FromDays(15) } },
        { "LockoutDuration", Valid with { LockoutDuration = TimeSpan.FromSeconds(59) } },
        { "LockoutDuration", Valid with { LockoutDuration = TimeSpan.FromHours(25) } },
        { "AccountLockoutThresholdInternet", Valid with { AccountLockoutThresholdInternet = 19 } },
        { "AccountLockoutThresholdInternet", Valid with { AccountLockoutThresholdInternet = 501 } },
        { "ApiTokenMaxLifetime", Valid with { ApiTokenMaxLifetime = TimeSpan.FromDays(731) } },
        { "RateLimitPerMinute", Valid with { RateLimitPerMinute = 0 } },
        { "RateLimitPerMinute", Valid with { RateLimitPerMinute = 1001 } },
        { "LockoutScope", Valid with { LockoutScope = (LockoutScope)7 } },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_value_out_of_range_is_reported_naming_the_setting(string name, IdentitySettingsSnapshot snapshot)
    {
        var error = Assert.Single(Errors(snapshot));
        Assert.Contains($"Identity:{name}", error);
    }

    [Fact]
    public void The_range_message_states_the_allowed_range()
    {
        var error = Assert.Single(Errors(Valid with { AccessTokenLifetime = TimeSpan.FromHours(2) }));
        Assert.Contains("00:05:00", error);
        Assert.Contains("01:00:00", error);
    }

    public static TheoryData<IdentitySettingsSnapshot> InRangeEdges => new()
    {
        Valid with { AccessTokenLifetime = TimeSpan.FromMinutes(5) },
        Valid with { AccessTokenLifetime = TimeSpan.FromMinutes(60) },
        Valid with { RefreshReuseLeeway = TimeSpan.FromSeconds(30), DeviceRefreshReuseLeeway = TimeSpan.Zero },
        Valid with { InvitationLifetime = TimeSpan.FromHours(1), LockoutDuration = TimeSpan.FromHours(24) },
        Valid with { AccountLockoutThresholdInternet = 20, RateLimitPerMinute = 1 },
        Valid with { AccountLockoutThresholdInternet = 500, RateLimitPerMinute = 1000 },
        Valid with { LockoutScope = LockoutScope.AccountAndSourceAddress },
    };

    [Theory]
    [MemberData(nameof(InRangeEdges))]
    public void Range_limits_are_inclusive(IdentitySettingsSnapshot snapshot) => Assert.Empty(Errors(snapshot));

    // Issue 0303: Identity:Reauthentication:ProofLifetime, 5 minutes, from 1 to 15.
    [Theory]
    [InlineData(1, true)]
    [InlineData(15, true)]
    [InlineData(0, false)]
    [InlineData(16, false)]
    public void The_reauthentication_proof_lifetime_goes_from_1_to_15_minutes(int minutes, bool valid)
    {
        Assert.Equal(TimeSpan.FromMinutes(5), Valid.ReauthenticationProofLifetime);
        var errors = Errors(Valid with { ReauthenticationProofLifetime = TimeSpan.FromMinutes(minutes) });
        if (valid)
            Assert.Empty(errors);
        else
            Assert.Contains("Identity:Reauthentication:ProofLifetime", Assert.Single(errors));
    }

    [Fact]
    public void The_lockout_threshold_is_fixed()
    {
        var error = Assert.Single(Errors(Valid with { LockoutThreshold = 10 }));
        Assert.Contains("Identity:LockoutThreshold", error);
        Assert.Contains("fixed", error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void At_least_one_public_url_is_required(string? value)
    {
        var none = new IdentitySettingsSnapshot { PublicUrls = value is null ? [] : [value] };
        Assert.NotEmpty(Errors(none));
        Assert.Contains(Errors(none), e => e.Contains("Identity:PublicUrls"));
    }

    [Theory]
    [InlineData("nube.example.org")]
    [InlineData("/relative")]
    [InlineData("ftp://nube.example.org")]
    [InlineData("not a url")]
    public void Public_urls_must_be_absolute_http_or_https(string url) =>
        Assert.Contains(Errors(new IdentitySettingsSnapshot { PublicUrls = ["https://ok.example.org", url] }),
            e => e.Contains("Identity:PublicUrls:1"));

    [Fact]
    public void The_first_public_url_is_canonical_without_trailing_slash() =>
        Assert.Equal("https://a.example.org", new IdentitySettingsSnapshot
        { PublicUrls = ["https://a.example.org/", "http://b.example.org"] }.CanonicalPublicUrl);

    [Fact]
    public void Several_problems_are_all_reported()
    {
        var errors = Errors(new IdentitySettingsSnapshot { AccessTokenLifetime = TimeSpan.Zero, LockoutThreshold = 1 });
        Assert.Equal(3, errors.Count); // lifetime, threshold, public urls
    }
}

public class IdentityOptionsTests
{
    [Fact]
    public void Options_map_to_a_snapshot_with_the_same_values_and_defaults()
    {
        var snapshot = new IdentityOptions { PublicUrls = ["https://a.example.org"] }.ToSnapshot();
        Assert.Equal(new IdentitySettingsSnapshot { PublicUrls = ["https://a.example.org"] }.AccessTokenLifetime, snapshot.AccessTokenLifetime);
        Assert.Equal(["https://a.example.org"], snapshot.PublicUrls);
        Assert.Equal(5, snapshot.LockoutThreshold);
    }

    [Fact]
    public void The_options_validator_reports_snapshot_errors_and_the_argon2_range()
    {
        var validator = new IdentityOptionsValidator();
        var options = new IdentityOptions { PublicUrls = ["https://a.example.org"] };
        Assert.True(validator.Validate(null, options).Succeeded);

        options.Argon2.MemoryKiB = 1024;
        options.Argon2.Iterations = 1;
        var result = validator.Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("Identity:Argon2:MemoryKiB"));
        Assert.Contains(result.Failures!, f => f.Contains("Identity:Argon2:Iterations"));
    }

    [Fact]
    public void The_settings_adapter_reads_the_current_options_each_time()
    {
        var monitor = new TestMonitor(new IdentityOptions { PublicUrls = ["https://a.example.org"] });
        var settings = new IdentitySettings(monitor);
        Assert.Equal(TimeSpan.FromMinutes(15), settings.Current.AccessTokenLifetime);
        monitor.Value = new IdentityOptions { PublicUrls = ["https://a.example.org"], AccessTokenLifetime = TimeSpan.FromMinutes(30) };
        Assert.Equal(TimeSpan.FromMinutes(30), settings.Current.AccessTokenLifetime);
    }

    private sealed class TestMonitor(IdentityOptions value) : Microsoft.Extensions.Options.IOptionsMonitor<IdentityOptions>
    {
        public IdentityOptions Value { get; set; } = value;
        public IdentityOptions CurrentValue => Value;
        public IdentityOptions Get(string? name) => Value;
        public IDisposable? OnChange(Action<IdentityOptions, string?> listener) => null;
    }
}
