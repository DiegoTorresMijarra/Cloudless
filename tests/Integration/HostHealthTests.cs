using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace DeviceCloud.Integration.Tests;

public class HostHealthTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Health_endpoint_returns_200()
    {
        var response = await factory.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
