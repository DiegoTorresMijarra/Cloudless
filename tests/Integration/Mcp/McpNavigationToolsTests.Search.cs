using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0276: <c>search_files</c>.</summary>
public sealed partial class McpNavigationToolsTests
{
    [Fact]
    public async Task The_search_finds_by_name_what_can_be_read_with_its_path_from_the_searched_node()
    {
        await using var w = await WorldAsync();
        await WriteAsEvaAsync(w, w.Year, "playa2.txt");
        await WriteAsEvaAsync(w, w.Private, "playa3.txt");
        await using var client = await w.ClientAsync(["read"], w.Photos);

        var found = await client.CallToolAsync("search_files", Args(("nodeId", w.Photos), ("query", "playa")));

        Assert.True(found.IsError is not true, Raw(found));
        var items = Data(found).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["playa.txt", "playa2.txt"], items.Select(i => Str(i, "name")).Order(StringComparer.Ordinal));
        Assert.All(items, i => Assert.Equal(("/Fotos/2024", w.Year), (Str(i, "path"), i.GetProperty("parentId").GetGuid())));
        Assert.All(items, i => Assert.Equal(5, i.GetProperty("size").GetInt64()));
        Assert.Contains("$.items[*].name", Untrusted(found));
        Assert.Contains("$.items[*].path", Untrusted(found));
        Assert.DoesNotContain("playa3", Raw(found), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_search_pages_and_refuses_what_it_has_to()
    {
        await using var w = await WorldAsync();
        await WriteAsEvaAsync(w, w.Year, "playa2.txt");
        await using var client = await w.ClientAsync(["read"], w.Photos);
        object?[] Search(Guid node, string query, int? limit = null, string? cursor = null) => [node, query, limit, cursor];
        async Task<ModelContextProtocol.Protocol.CallToolResult> CallAsync(object?[] a) =>
            await client.CallToolAsync("search_files", Args(("nodeId", a[0]), ("query", a[1]), ("limit", a[2]), ("cursor", a[3])));

        var first = await CallAsync(Search(w.Photos, "playa", 1));
        var cursor = Str(Data(first), "nextCursor");
        var rest = await CallAsync(Search(w.Photos, "playa", 500, cursor));
        Assert.Equal((1, 1), (Data(first).GetProperty("items").GetArrayLength(), Data(rest).GetProperty("items").GetArrayLength()));

        var outside = await CallAsync(Search(w.Root, "playa"));
        Assert.Equal("node_not_found", Str(Data(outside), "code"));
        var tooShort = await CallAsync(Search(w.Photos, "pl"));
        Assert.Equal(("search_query_too_short", 3), (Str(Data(tooShort), "code"), Data(tooShort).GetProperty("details").GetProperty("minChars").GetInt32()));
        Assert.Equal("invalid_arguments", Str(Data(await CallAsync(Search(w.Photos, "playa", 0))), "code"));
        Assert.Equal("invalid_cursor", Str(Data(await CallAsync(Search(w.Photos, "other", null, cursor))), "code"));
    }

    private async Task WriteAsEvaAsync(World w, Guid parent, string name)
    {
        var eva = await UserIdAsync(w.Mcp.Database, "eva");
        await using var scope = w.Mcp.Host.Factory.Services.CreateAsyncScope();
        var owner = new CurrentPrincipal(PrincipalType.User, eva, eva, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        Assert.IsType<InlineWriteResult.Written>(await scope.ServiceProvider.GetRequiredService<WriteInlineFile>()
            .WriteAsync(owner, new InlineWriteRequest(parent, name, NamePolicy.FailIfExists), "playa"u8.ToArray(), confirm: false, null, CancellationToken.None));
    }
}
