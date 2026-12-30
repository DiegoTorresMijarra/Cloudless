using System.Text.Json;

namespace DeviceCloud.Contract.Tests.Mcp;

using Api = DeviceCloud.Agent.E2E.Api;

/// <summary>Out of band approval, MRTR and the sharing delta of <c>move_node</c>, through the whole server (issues 0295 and 0302).</summary>
[Collection(McpServer.Collection)]
public sealed class McpConfirmationContractTests(McpServer server)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Token_requires_out_of_band_approval_by_default(bool mrtr)
    {
        var (ana, root, folder) = await WorldAsync();
        await using var ai = await server.WithTokenAsync(ana, root, mrtr: mrtr);

        var asked = await ai.OkAsync("delete_node", new { nodeId = folder });

        Assert.Equal("approval_required", asked.GetProperty("status").GetString());
        Assert.Empty(ai.Asked);
        Assert.Contains("docs", await McpServer.NamesAsync(ana, root));
        var id = asked.GetProperty("approvalId").GetString()!;
        var decided = await McpWorld.ApproveAsync(ana, id);
        Assert.Equal("succeeded", decided.GetProperty("status").GetString());
        Assert.DoesNotContain("docs", await McpServer.NamesAsync(ana, root));
        Assert.Equal("succeeded", (await ai.OkAsync("get_approval", new { approvalId = id })).GetProperty("status").GetString());
    }

    [Fact]
    public async Task With_MRTR_the_answer_of_the_person_decides_and_cannot_be_replayed()
    {
        var (ana, root, folder) = await WorldAsync();
        await using var refusing = await server.WithTokenAsync(ana, root, oob: false, mrtr: true, confirm: false);
        await using var ai = await server.WithTokenAsync(ana, root, oob: false, mrtr: true);

        var cancelled = await refusing.OkAsync("delete_node", new { nodeId = folder });
        Assert.Equal("cancelled_by_user", cancelled.GetProperty("status").GetString());
        Assert.Single(refusing.Asked);
        Assert.Contains("docs", await McpServer.NamesAsync(ana, root));

        var deleted = await ai.CallAsync("delete_node", new { nodeId = folder });
        Assert.NotEqual(true, deleted.IsError);
        Assert.Single(ai.Asked);
        Assert.DoesNotContain("docs", await McpServer.NamesAsync(ana, root));
        // Back where it was, so that only the confirmation itself can be refused.
        await ana.PostAsync($"/api/trash/{folder}/restore");
        var replayed = await ai.ReplayLastCallAsync();
        Assert.True(replayed.Contains("confirmation_invalid", StringComparison.Ordinal), replayed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moving_to_an_equally_shared_folder_needs_no_confirmation(bool mrtr)
    {
        var (ana, root, docs) = await WorldAsync();
        var archive = await McpServer.FolderAsync(ana, root, "archivo");
        await using var ai = await server.WithTokenAsync(ana, root, oob: false, mrtr: mrtr);
        var file = (await McpWorld.WriteAsync(ai, docs, "a.txt", "a")).Node;

        await ai.OkAsync("move_node", new { nodeId = file, newParentId = archive });

        Assert.Empty(ai.Asked);
        Assert.Equal(["a.txt"], await McpServer.NamesAsync(ana, archive));
    }

    [Fact]
    public async Task Moving_to_a_more_shared_folder_asks_without_names_or_requests_approval_listing_them()
    {
        var (ana, root, docs) = await WorldAsync();
        var (family, members) = await SharedFolderAsync(server, ana, root);
        await using var refusing = await server.WithTokenAsync(ana, root, oob: false, mrtr: true, confirm: false);
        await using var ai = await server.WithTokenAsync(ana, root, oob: false, mrtr: true);
        await using var plain = await server.WithTokenAsync(ana, root, oob: false);
        var diary = (await McpWorld.WriteAsync(ai, docs, "diario.txt", "d")).Node;
        var move = new { nodeId = diary, newParentId = family };

        var cancelled = await refusing.OkAsync("move_node", move);
        Assert.Equal("cancelled_by_user", cancelled.GetProperty("status").GetString());
        var message = Assert.Single(refusing.Asked);
        Assert.Contains("3 personas más podrán ver «diario.txt»", message);
        Assert.DoesNotContain(members, m => message.Contains(m, StringComparison.Ordinal));

        var asked = await plain.OkAsync("move_node", move);
        Assert.Equal("approval_required", asked.GetProperty("status").GetString());
        var detail = (await ana.GetAsync($"/api/approvals/{asked.GetProperty("approvalId").GetString()}")).GetProperty("view").ToString();
        Assert.All(members, m => Assert.Contains(m, detail));
        Assert.Empty(await McpServer.NamesAsync(ana, family));

        await ai.OkAsync("move_node", move);
        Assert.Equal(["diario.txt"], await McpServer.NamesAsync(ana, family));
    }

    [Fact]
    public async Task A_deny_on_the_destination_takes_that_person_out_of_the_new_readers()
    {
        var (ana, root, docs) = await WorldAsync();
        var (family, _) = await SharedFolderAsync(server, ana, root);
        var pepe = await server.CreateUserAsync("pepe");
        await ana.PutAsync($"/api/nodes/{family}/acl/entries/user/{pepe.UserId}", new { allow = Array.Empty<string>(), deny = new[] { "read" } });
        await using var ai = await server.WithTokenAsync(ana, root, oob: false);
        var diary = (await McpWorld.WriteAsync(ai, docs, "diario.txt", "d")).Node;

        var asked = await ai.OkAsync("move_node", new { nodeId = diary, newParentId = family });

        var detail = (await ana.GetAsync($"/api/approvals/{asked.GetProperty("approvalId").GetString()}")).GetProperty("view").ToString();
        Assert.DoesNotContain(pepe.UserName, detail);
    }

    [Fact]
    public async Task A_truncated_count_of_readers_asks_for_confirmation_anyway()
    {
        await using var small = await McpServer.StartAsync(("Mcp__SharingDelta__MaxPrincipals", "10"));
        var ana = await small.CreateUserAsync("ana");
        var root = await McpServer.PersonalRootAsync(ana);
        var docs = await McpServer.FolderAsync(ana, root, "docs");
        var (family, _) = await SharedFolderAsync(small.Root, ana, root, p => small.CreateUserAsync(p), 11);
        var token = await McpServer.TokenAsync(ana, [root], oob: false);
        await using var ai = await McpSession.ConnectAsync(small.Url, t => t.AdditionalHeaders = McpServer.Bearer(token.Secret), mrtr: true, confirm: false);
        var diary = (await McpWorld.WriteAsync(ai, docs, "diario.txt", "d")).Node;

        var cancelled = await ai.OkAsync("move_node", new { nodeId = diary, newParentId = family });

        Assert.Equal("cancelled_by_user", cancelled.GetProperty("status").GetString());
        Assert.Single(ai.Asked);
    }

    [Fact]
    public async Task Refused_moves_say_why_and_ask_nothing()
    {
        var (ana, root, docs) = await WorldAsync();
        var photos = await McpServer.FolderAsync(ana, root, "fotos");
        var work = (await server.Root.PostAsync("/api/spaces", new { name = $"Trabajo-{ana.UserName}", ownerUserId = ana.UserId })).GetProperty("rootNodeId").GetGuid();
        await using var wide = await ScopedAsync(ana, [root, work]);
        await using var narrow = await ScopedAsync(ana, [docs]);
        await using var still = await ScopedAsync(ana, [root], actions: ["read", "write"]);
        await server.Root.PutAsync($"/api/nodes/{work}/acl/entries/user/{ana.UserId}",
            new { allow = new[] { "read", "write", "move" }, deny = Array.Empty<string>() });
        var file = (await McpWorld.WriteAsync(wide, docs, "a.txt", "a")).Node;

        foreach (var (ai, target, code) in new[]
        {
            (wide, work, "cross_space_move_not_allowed"), (narrow, photos, "node_not_found"), (still, photos, "node_action_denied"),
        })
        {
            var refused = await ai.CallAsync("move_node", new { nodeId = file, newParentId = target });
            Assert.Equal(code, refused.StructuredContent!.Value.GetProperty("code").GetString());
            Assert.Empty(ai.Asked);
        }

        Assert.Equal(["a.txt"], await McpServer.NamesAsync(ana, docs));
    }

    private async Task<McpSession> ScopedAsync(Api user, Guid[] scope, string[]? actions = null)
    {
        var (_, secret) = await McpServer.TokenAsync(user, scope, oob: false, actions);
        return await McpSession.ConnectAsync(server.Url, t => t.AdditionalHeaders = McpServer.Bearer(secret), mrtr: true, confirm: true);
    }

    private async Task<(Api Ana, Guid Root, Guid Docs)> WorldAsync()
    {
        var ana = await server.CreateUserAsync("ana");
        var root = await McpServer.PersonalRootAsync(ana);
        return (ana, root, await McpServer.FolderAsync(ana, root, "docs"));
    }

    private static Task<(Guid Folder, string[] Members)> SharedFolderAsync(McpServer on, Api ana, Guid root) =>
        SharedFolderAsync(on.Root, ana, root, p => on.CreateUserAsync(p));

    private static async Task<(Guid Folder, string[] Members)> SharedFolderAsync(Api admin, Api ana, Guid root, Func<string, Task<Api>> create, int count = 3)
    {
        var family = await McpServer.FolderAsync(ana, root, "familia");
        var group = (await admin.PostAsync("/api/admin/groups", new { name = $"Familia-{ana.UserName}" })).GetProperty("id").GetGuid();
        var members = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var member = await create($"miembro{i}");
            await admin.PutAsync($"/api/admin/groups/{group}/members/{member.UserId}", new { });
            members.Add(member.UserName);
        }

        await ana.PutAsync($"/api/nodes/{family}/acl/entries/group/{group}", new { allow = new[] { "read" }, deny = Array.Empty<string>() });
        return (family, [.. members]);
    }
}
