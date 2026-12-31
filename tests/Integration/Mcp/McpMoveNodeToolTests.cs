using System.Text.Json;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Confirmations;
using DeviceCloud.Storage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using World = DeviceCloud.Integration.Tests.Mcp.McpDestructiveToolsTests.World;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0302: <c>move_node</c> asks only when somebody else would see the Node, or when it would lose Versions.</summary>
public sealed class McpMoveNodeToolTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string NoMrtr = "2025-11-25";
    private static readonly string[] Mover = ["read", "write", "move"];
    private static readonly string[] People = ["pepe", "lola", "nico"];

    [Fact]
    public async Task Moving_to_an_equally_shared_folder_does_not_ask()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: false, actions: Mover);

        var result = await ai.CallToolAsync("move_node", Move(w.File, w.Other, "c.txt"));

        Assert.True(result.IsError != true, Raw(result));
        Assert.Equal(("c.txt", w.Other.ToString()), (Text(result, "name"), Text(result, "parentId")));
        Assert.Equal((w.Other, "c.txt"), await WhereAsync(w));
        Assert.Empty(w.Asked);
        Assert.Equal(0, await w.RequestsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moving_to_a_more_shared_folder_asks_with_the_number_of_people(bool confirm)
    {
        await using var w = await WorldAsync();
        await ShareAsync(w, w.Other);
        var ai = await w.ClientAsync(oob: false, confirm, actions: Mover);

        var result = await ai.CallToolAsync("move_node", Move(w.File, w.Other));

        Assert.Equal(["3 personas más podrán ver «a.txt». Se moverá a «Otra»"], w.Asked);
        Assert.All(People, p => Assert.DoesNotContain(p, Raw(result)));
        if (confirm)
            Assert.True(result.IsError != true, Raw(result));
        else
            Assert.Equal("cancelled_by_user", Text(result, "status"));
        Assert.Equal((confirm ? w.Other : w.Folder, "a.txt"), await WhereAsync(w));
    }

    [Fact]
    public async Task Without_MRTR_the_request_lists_who_will_see_it_only_to_the_approver()
    {
        await using var w = await WorldAsync();
        await ShareAsync(w, w.Other);
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Mover, protocol: NoMrtr);

        var result = await ai.CallToolAsync("move_node", Move(w.File, w.Other));

        Assert.Equal("approval_required", Text(result, "status"));
        Assert.All(People, p => Assert.DoesNotContain(p, Raw(result)));
        var id = result.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        var readers = (await w.DetailAsync(id)).GetProperty("view").GetProperty("newReaders").EnumerateArray()
            .Select(r => r.GetProperty("userName").GetString()!).Order().ToArray();
        Assert.Equal(People.Order(), readers);
        Assert.Equal((w.Folder, "a.txt"), await WhereAsync(w));
        await w.ApproveAsync(id);
        Assert.Equal((w.Other, "a.txt"), await WhereAsync(w));
    }

    [Fact]
    public async Task A_truncated_calculation_asks_all_the_same()
    {
        await using var w = await WorldAsync(s => s.AddSingleton(new SharingDeltaSettings(2)));
        await ShareAsync(w, w.Other);
        var ai = await w.ClientAsync(oob: false, confirm: false, actions: Mover);

        var result = await ai.CallToolAsync("move_node", Move(w.File, w.Other));

        Assert.Equal(["Puede que más personas puedan ver «a.txt». Se moverá a «Otra»"], w.Asked);
        Assert.Equal("cancelled_by_user", Text(result, "status"));
        Assert.Equal((w.Folder, "a.txt"), await WhereAsync(w));
    }

    [Fact]
    public async Task A_destination_that_purges_Versions_asks_first()
    {
        await using var w = await WorldAsync();
        // One old Version stays under maxVersions 1: a third content makes the move purge one.
        await w.WriteAsync("a.txt", "tres", NamePolicy.AddVersion);
        var policy = await SendAsync(w.Mcp.Host, HttpMethod.Put, $"/api/nodes/{w.Other}/versioning",
            new { enabled = true, maxVersions = 1, confirm = true }, w.Bearer);
        Assert.True(policy.IsSuccessStatusCode, await policy.Content.ReadAsStringAsync());
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Mover);

        var result = await ai.CallToolAsync("move_node", Move(w.File, w.Other));

        Assert.True(result.IsError != true, Raw(result));
        Assert.Equal(["Mover «a.txt»: se perderá 1 Versión anterior. Se moverá a «Otra»"], w.Asked);
        Assert.Equal((w.Other, "a.txt"), await WhereAsync(w));
    }

    [Fact]
    public async Task A_rename_does_not_look_at_who_reads_and_needs_something_to_change()
    {
        await using var w = await WorldAsync(s => s.AddSingleton(new SharingDeltaSettings(2)));
        await ShareAsync(w, w.Folder);
        var ai = await w.ClientAsync(oob: false, confirm: false, actions: Mover);

        var renamed = await ai.CallToolAsync("move_node", Move(w.File, null, "c.txt"));
        var nothing = await ai.CallToolAsync("move_node", Move(w.File, null));

        Assert.True(renamed.IsError != true, Raw(renamed));
        Assert.Equal("invalid_arguments", Text(nothing, "code"));
        Assert.Equal((w.Folder, "c.txt"), await WhereAsync(w));
        Assert.Empty(w.Asked);
    }

    [Fact]
    public async Task Another_Space_is_refused()
    {
        await using var w = await WorldAsync();
        var created = await SendAsync(w.Mcp.Host, HttpMethod.Post, "/api/spaces", new { name = "Trabajo", ownerUserId = w.User },
            await LoginAsync(w.Mcp.Host, "root"));
        var elsewhere = (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid();
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Mover, alsoScope: elsewhere);

        var result = await ai.CallToolAsync("move_node", Move(w.File, elsewhere));

        Assert.Equal("cross_space_move_not_allowed", Text(result, "code"));
        Assert.Equal((w.Folder, "a.txt"), await WhereAsync(w));
    }

    [Fact]
    public async Task A_destination_out_of_scope_does_not_exist()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Mover, scope: w.Folder);

        var result = await ai.CallToolAsync("move_node", Move(w.File, w.Other));

        Assert.Equal("node_not_found", Text(result, "code"));
        Assert.Equal((w.Folder, "a.txt"), await WhereAsync(w));
    }

    [Fact]
    public async Task Without_move_nothing_is_asked_and_the_denial_is_audited()
    {
        await using var w = await WorldAsync();
        await ShareAsync(w, w.Other);
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "write"]);

        var result = await ai.CallToolAsync("move_node", Move(w.File, w.Other));

        Assert.Equal("node_action_denied", Text(result, "code"));
        Assert.Empty(w.Asked);
        Assert.Equal(0, await w.RequestsAsync());
        Assert.Contains("\"move\"", await w.AuditDetailsAsync("storage.access.denied"));
        Assert.Equal((w.Folder, "a.txt"), await WhereAsync(w));
    }

    private Task<World> WorldAsync(Action<IServiceCollection>? configure = null) =>
        McpDestructiveToolsTests.WorldAsync(fixture, "Fotos", configure: configure,
            settings: new() { ["Identity:RateLimitPerMinute"] = "1000" });

    // A group of three users with read on the Node.
    private static async Task ShareAsync(World w, Guid node)
    {
        var admin = await LoginAsync(w.Mcp.Host, "root");
        var created = await SendAsync(w.Mcp.Host, HttpMethod.Post, "/api/admin/groups", new { name = "Familia" }, admin);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var group = (await JsonAsync(created)).GetProperty("id").GetGuid();
        foreach (var name in People)
        {
            var user = await SeedUserAsync(w.Mcp.Host, name, IdentityRole.User);
            var added = await SendAsync(w.Mcp.Host, HttpMethod.Put, $"/api/admin/groups/{group}/members/{user.Value}", null, admin);
            Assert.True(added.IsSuccessStatusCode, await added.Content.ReadAsStringAsync());
        }

        var granted = await SendAsync(w.Mcp.Host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/group/{group}",
            new { allow = new[] { "read" }, deny = Array.Empty<string>() }, w.Bearer);
        Assert.True(granted.IsSuccessStatusCode, await granted.Content.ReadAsStringAsync());
    }

    private static async Task<(Guid, string)> WhereAsync(World w)
    {
        var node = await JsonAsync(await SendAsync(w.Mcp.Host, HttpMethod.Get, $"/api/nodes/{w.File}", null, w.Bearer));
        return (node.GetProperty("parentId").GetGuid(), node.GetProperty("name").GetString()!);
    }

    private static Dictionary<string, object?> Move(Guid node, Guid? parent, string? name = null)
    {
        var arguments = new Dictionary<string, object?> { ["nodeId"] = node };
        if (parent is not null)
            arguments["newParentId"] = parent;
        if (name is not null)
            arguments["newName"] = name;
        return arguments;
    }

    private static string Text(CallToolResult result, string property) =>
        result.StructuredContent is { } content && content.TryGetProperty(property, out var value) ? value.GetString()! : Raw(result);

    private static string Raw(CallToolResult result) => JsonSerializer.Serialize(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions);
}
