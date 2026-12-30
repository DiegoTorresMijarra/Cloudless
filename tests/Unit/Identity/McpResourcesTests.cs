using DeviceCloud.Identity.Application.Clients;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

public sealed class McpResourcesTests
{
    private static readonly IReadOnlyList<string> PublicUrls = ["https://nube.casa/", "https://192.168.1.10:8443", "https://casa.example/nube"];

    [Theory]
    [InlineData("https://nube.casa/mcp", "https://nube.casa/mcp")]
    [InlineData("HTTPS://Nube.Casa:443/mcp", "https://nube.casa/mcp")]
    [InlineData("https://192.168.1.10:8443/mcp", "https://192.168.1.10:8443/mcp")]
    [InlineData("https://casa.example/nube/mcp", "https://casa.example/nube/mcp")]
    public void Recognizes_the_MCP_resource_of_a_public_url(string requested, string expected) =>
        Assert.Equal(expected, McpResources.Match(requested, PublicUrls));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mcp")]
    [InlineData("https://nube.casa")]
    [InlineData("https://nube.casa/mcp/")]
    [InlineData("https://nube.casa//mcp")]
    [InlineData("https://nube.casa/MCP")]
    [InlineData("https://nube.casa/mcp?x=1")]
    [InlineData("https://nube.casa/mcp#x")]
    [InlineData("https://nube.casa:8443/mcp")]
    [InlineData("http://nube.casa/mcp")]
    [InlineData("https://user@nube.casa/mcp")]
    [InlineData("https://nube.casa/x/../mcp")]
    [InlineData("https://otra.casa/mcp")]
    [InlineData("https://casa.example/mcp")]
    public void Rejects_anything_else(string? requested) => Assert.Null(McpResources.Match(requested, PublicUrls));
}
