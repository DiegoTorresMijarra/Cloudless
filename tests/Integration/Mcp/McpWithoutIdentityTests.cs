using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0265: a Host without Identity (no database) has nothing to authenticate against, so /mcp adds no scheme.</summary>
public sealed class McpWithoutIdentityTests
{
    [Theory]
    [InlineData("/mcp")]
    [InlineData("/health/live")]
    [InlineData("/no-such-route")]
    public async Task A_bearer_request_to_a_host_without_identity_is_answered(string path)
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "x");

        using var response = await client.GetAsync(path);

        Assert.True((int)response.StatusCode < 500, $"{path}: {response.StatusCode}");
    }

    [Fact]
    public async Task A_host_without_identity_has_no_mcp_scheme_that_could_become_the_default()
    {
        await using var factory = new WebApplicationFactory<Program>();
        var schemes = factory.Services.GetRequiredService<IAuthenticationSchemeProvider>();

        Assert.Null(await schemes.GetDefaultAuthenticateSchemeAsync());
        Assert.Null(await schemes.GetSchemeAsync("McpCredential"));
        Assert.Null(await factory.Services.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync("McpCredential"));
    }
}
