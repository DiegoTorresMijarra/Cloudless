using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

public sealed partial class OAuthClientFlowTests
{
    [Fact]
    public async Task The_navigation_tools_work_with_the_grant_of_an_oauth_client()
    {
        await using var host = await StartMcpAsync();
        var (_, diego, _, access) = await McpTokenAsync(host);
        await using var client = await ConnectAsync(host, access);
        var folder = ConsentFolders[diego.Value];

        var roots = await client.CallToolAsync("list_roots");
        var children = await client.CallToolAsync("list_children", new Dictionary<string, object?> { ["nodeId"] = folder });
        var usage = await client.CallToolAsync("storage_usage");

        Assert.True(roots.IsError is not true && children.IsError is not true && usage.IsError is not true);
        Assert.Equal(folder, Assert.Single(roots.StructuredContent!.Value.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }
}
