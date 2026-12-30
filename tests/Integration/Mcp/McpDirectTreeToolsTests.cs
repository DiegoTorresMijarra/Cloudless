using DeviceCloud.Integration.Tests.Identity;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using Xunit;
using World = DeviceCloud.Integration.Tests.Mcp.McpDestructiveToolsTests.World;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0281: <c>create_folder</c> and <c>restore_from_trash</c>, which run without asking.</summary>
public sealed class McpDirectTreeToolsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private Task<World> WorldAsync() => McpDestructiveToolsTests.WorldAsync(fixture, "2024");

    private static async Task<CallToolResult> CreateAsync(McpClient client, Guid parent, string name) =>
        await client.CallToolAsync("create_folder", new Dictionary<string, object?> { ["parentId"] = parent, ["name"] = name });

    private static async Task<CallToolResult> RestoreAsync(McpClient client, Guid node, string? newName = null) =>
        await client.CallToolAsync("restore_from_trash", new Dictionary<string, object?> { ["nodeId"] = node, ["newName"] = newName });

    private static string? Text(CallToolResult result, string name) => result.StructuredContent?.GetProperty(name).GetString();

    [Fact]
    public async Task A_folder_is_created_without_asking_and_audited_as_the_AI()
    {
        await using var w = await WorldAsync();
        var client = await w.ClientAsync(oob: true, confirm: false, actions: ["read", "write"]);

        var result = await CreateAsync(client, w.Folder, "Facturas");

        Assert.False(result.IsError ?? false, result.StructuredContent?.GetRawText());
        Assert.Equal("Facturas", Text(result, "name"));
        Assert.Equal("active", await w.StateAsync(result.StructuredContent!.Value.GetProperty("nodeId").GetGuid()));
        Assert.Empty(w.Asked);
        Assert.Equal(0, await w.RequestsAsync());
        Assert.Contains("mcpCallId", await w.AuditDetailsAsync("storage.node.created"));
        Assert.Contains("Token", await w.AuditPrincipalsAsync("storage.node.created"));
    }

    [Fact]
    public async Task Without_write_it_is_node_action_denied_and_audited()
    {
        await using var w = await WorldAsync();
        var client = await w.ClientAsync(oob: false, confirm: true, actions: ["read"]);

        var result = await CreateAsync(client, w.Folder, "Facturas");

        Assert.Equal("node_action_denied", Text(result, "code"));
        Assert.NotEmpty(await w.AuditPrincipalsAsync("storage.access.denied"));
    }

    [Theory]
    [InlineData("Facturas", "name_conflict")]
    [InlineData("a/b", "invalid_name")]
    public async Task A_refused_name_keeps_the_code_of_the_use_case(string name, string code)
    {
        await using var w = await WorldAsync();
        var client = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "write"]);
        Assert.False((await CreateAsync(client, w.Folder, "Facturas")).IsError ?? false);

        Assert.Equal(code, Text(await CreateAsync(client, w.Folder, name), "code"));
    }

    [Fact]
    public async Task A_parent_out_of_scope_does_not_exist()
    {
        await using var w = await WorldAsync();
        var client = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "write"], scope: w.Folder);

        Assert.Equal("node_not_found", Text(await CreateAsync(client, w.Other, "x"), "code"));
        Assert.Equal("node_not_found", Text(await CreateAsync(client, Guid.NewGuid(), "x"), "code"));
    }

    [Fact]
    public async Task A_Space_being_deleted_is_space_deleting()
    {
        await using var w = await WorldAsync();
        var client = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "write"]);
        await using (var db = NpgsqlDataSource.Create(fixture.ConnectionStringFor(w.Mcp.Database)))
        await using (var command = db.CreateCommand("UPDATE storage.spaces SET \"State\" = 'Deleting'"))
            await command.ExecuteNonQueryAsync();

        Assert.Equal("space_deleting", Text(await CreateAsync(client, w.Folder, "x"), "code"));
    }

    [Fact]
    public async Task A_folder_is_restored_from_the_trash_without_asking()
    {
        await using var w = await WorldAsync();
        var client = await w.ClientAsync(oob: true, confirm: false, actions: ["read", "write", "restore"]);
        await w.TrashAsync(w.Folder);

        var result = await RestoreAsync(client, w.Folder);

        Assert.False(result.IsError ?? false, result.StructuredContent?.GetRawText());
        Assert.Equal("active", await w.StateAsync(w.Folder));
        Assert.Empty(w.Asked);
        Assert.Equal(0, await w.RequestsAsync());
        Assert.Contains("Token", await w.AuditPrincipalsAsync("storage.node.restored"));
        Assert.Contains("mcpCallId", await w.AuditDetailsAsync("storage.node.restored"));
    }

    [Fact]
    public async Task A_taken_name_is_not_overwritten_and_a_new_one_restores()
    {
        await using var w = await WorldAsync();
        var client = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "write", "restore"]);
        await w.TrashAsync(w.Folder);
        var taken = await w.FolderAsync("2024");

        Assert.Equal("name_conflict", Text(await RestoreAsync(client, w.Folder), "code"));
        var result = await RestoreAsync(client, w.Folder, "2024 bis");

        Assert.False(result.IsError ?? false, result.StructuredContent?.GetRawText());
        Assert.Equal("active", await w.StateAsync(taken));
        Assert.Equal("active", await w.StateAsync(w.Folder));
    }

    [Fact]
    public async Task Restore_needs_write_on_the_original_parent()
    {
        await using var w = await WorldAsync();
        var client = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "restore"]);
        await w.TrashAsync(w.Folder);

        Assert.Equal("node_action_denied", Text(await RestoreAsync(client, w.Folder), "code"));
        Assert.Equal("trashed", await w.StateAsync(w.Folder));
    }
}
