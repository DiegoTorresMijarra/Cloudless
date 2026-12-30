using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0265: a Host without Identity (no database) has nothing to authenticate against, so /mcp adds no scheme.</summary>
public sealed class McpWithoutIdentityTests
{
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
