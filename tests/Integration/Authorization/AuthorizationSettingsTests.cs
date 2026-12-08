using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Application.Settings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>Issue 0076: the Host reads, defaults and validates the Authorization settings at startup. It needs no database.</summary>
public sealed class AuthorizationSettingsTests
{
    private static WebApplicationFactory<Program> Host(IDictionary<string, string?> settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in settings)
                b.UseSetting(key, value);
        });

    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException) yield return e;
    }

    [Fact]
    public async Task Without_an_Authorization_section_the_documented_defaults_apply()
    {
        await using var factory = Host(new Dictionary<string, string?>());
        using var client = factory.CreateClient();

        var s = factory.Services.GetRequiredService<IAuthorizationSettings>().Current;

        Assert.Equal(256, s.MaxAcesPerNode);
        Assert.Equal(4, s.MaxConcurrentAclMutations);
        Assert.Equal(TimeSpan.FromSeconds(5), s.AclMutationQueueTimeout);
        Assert.Equal(3, s.AncestorRecheckAttempts);
        Assert.Equal(3, s.TransactionRetry.MaxAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(50), s.TransactionRetry.BaseDelay);
        Assert.Equal(200, s.SharedWithMePageMaxSize);
        Assert.Equal(TimeSpan.FromDays(7), s.MaintenanceReconcileInterval);
    }

    [Fact]
    public async Task Values_from_configuration_override_the_defaults()
    {
        await using var factory = Host(new Dictionary<string, string?> { ["Authorization:MaxAcesPerNode"] = "64" });
        using var client = factory.CreateClient();

        Assert.Equal(64, factory.Services.GetRequiredService<IAuthorizationSettings>().Current.MaxAcesPerNode);
    }

    [Fact]
    public async Task An_out_of_range_value_stops_the_startup_naming_the_setting()
    {
        await using var factory = Host(new Dictionary<string, string?> { ["Authorization:MaxAcesPerNode"] = "5" });

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));

        Assert.Contains(Chain(error), e => e.Message.Contains("Authorization:MaxAcesPerNode must be between 16 and 4096"));
    }

    [Fact]
    public void The_validator_accepts_the_defaults_and_reports_every_bad_value()
    {
        Assert.Empty(AuthorizationSettingsValidator.Validate(new AuthorizationSettingsSnapshot()));

        var errors = AuthorizationSettingsValidator.Validate(new AuthorizationSettingsSnapshot
        {
            MaxConcurrentAclMutations = 0,
            SharedWithMePageMaxSize = 5000,
            TransactionRetry = new TransactionRetrySettings(0, TimeSpan.FromMilliseconds(1)),
        });

        Assert.Equal(4, errors.Count);
        Assert.Contains(errors, e => e.StartsWith("Authorization:MaxConcurrentAclMutations"));
        Assert.Contains(errors, e => e.StartsWith("Authorization:SharedWithMePageMaxSize"));
        Assert.Contains(errors, e => e.StartsWith("Authorization:TransactionRetry:MaxAttempts"));
        Assert.Contains(errors, e => e.StartsWith("Authorization:TransactionRetry:BaseDelay"));
    }
}
