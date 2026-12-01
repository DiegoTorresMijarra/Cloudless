using Microsoft.AspNetCore.Hosting;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Infrastructure.Passwords;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0018: the Host wires Argon2id, the real common-password list and the policy validator.</summary>
public sealed class PasswordModuleTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{

    private WebApplicationFactory<Program> Host(Action<IWebHostBuilder>? extra = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:DeviceCloud", fixture.ConnectionStringFor("postgres")); // reachable: the ring check always runs
            b.UseTemporaryBlobRoot();
            b.UseDataProtectionCertificate();
            b.UseSetting("Identity:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Audit:ApplyMigrationsOnStartup", "false");
            b.UseSetting("Identity:PublicUrls:0", "https://nube.example.org");
            extra?.Invoke(b);
        });

    [Fact]
    public async Task The_host_hashes_with_the_configured_parameters_and_validates_with_the_real_list()
    {
        await using var factory = Host(b =>
        {
            b.UseSetting("Identity:Argon2:MemoryKiB", "19456");
            b.UseSetting("Identity:Argon2:Iterations", "2");
        });
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();

        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var phc = hasher.Hash("caballo grapa batería");
        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", phc);
        Assert.Equal(PasswordVerification.Succeeded, hasher.Verify("caballo grapa batería", phc));

        var validator = scope.ServiceProvider.GetRequiredService<IPasswordPolicyValidator>();
        Assert.Equal(["common_password"], validator.Validate("Q1W2E3R4T5Y6", "diego").Reasons);
        Assert.True(validator.Validate("caballo grapa batería", "diego").IsValid);
        Assert.InRange(((CommonPasswordList)scope.ServiceProvider.GetRequiredService<ICommonPasswordList>()).Count, 90_000, 110_000);
    }

    [Fact]
    public async Task The_host_defaults_to_the_parameters_decided_by_the_user()
    {
        await using var factory = Host();
        using var client = factory.CreateClient();

        var hasher = factory.Services.GetRequiredService<IPasswordHasher>();

        Assert.StartsWith("$argon2id$v=19$m=65536,t=3,p=1$", hasher.DummyHash);
    }
}
