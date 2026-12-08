using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Host.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>Issue 0077: the Api error handler turns <see cref="AuthorizationBusyException"/> into 503 <c>authorization_busy</c> with <c>Retry-After</c>.</summary>
public sealed class AuthorizationBusyMappingTests
{
    [Fact]
    public async Task AuthorizationBusyException_is_answered_503_authorization_busy_with_Retry_After()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.UseStorageBusyMapping();
        app.MapGet("/test/busy", (Func<IResult>)(() => throw new AuthorizationBusyException("the path kept changing", null, TimeSpan.FromSeconds(2))));
        await app.StartAsync();

        var response = await app.GetTestClient().GetAsync("/test/busy");

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("2", Assert.Single(response.Headers.GetValues("Retry-After")));
        Assert.Contains("authorization_busy", await response.Content.ReadAsStringAsync());
    }
}
