using System.Text.Json;

namespace DeviceCloud.Agent.E2E;

/// <summary>Issue 0212: the published Linux agent against the server in a container.</summary>
public sealed partial class AgentScenarios(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task First_copy_and_incremental()
    {
        await using var pc = await Pc.LinkedAsync(server, "incremental");
        var docs = pc.Source("Docs", 200);
        var job = await pc.CreateJobAsync("Docs", docs);

        await pc.RunNowAsync();
        Assert.Equal(200, await pc.LastStatAsync(job, "uploaded"));

        foreach (var file in new[] { "f000.txt", "f002.txt", "f004.txt" })
            File.AppendAllText(Path.Combine(docs, file), "changed");
        File.WriteAllText(Path.Combine(docs, "new1.txt"), "new 1");
        File.WriteAllText(Path.Combine(docs, "sub", "new2.txt"), "new 2");
        await pc.RunNowAsync();

        Assert.Equal(5, await pc.LastStatAsync(job, "uploaded"));
        Assert.Equal(Pc.Tree(docs), await ServerTreeAsync(pc, "Docs"));
    }

    [UuidFact]
    public async Task Deletions_go_to_the_trash_and_a_mass_deletion_waits_for_confirmation()
    {
        await using var pc = await Pc.LinkedAsync(server, "deletions");
        var docs = pc.Source("Docs", 202);
        var job = await pc.CreateJobAsync("Docs", docs);
        await pc.RunNowAsync();

        File.Delete(Path.Combine(docs, "f000.txt"));
        File.Delete(Path.Combine(docs, "f002.txt"));
        await pc.RunNowAsync();
        Assert.Equal(2, await pc.LastStatAsync(job, "deleted"));
        var kept = Pc.Tree(docs);
        Assert.Equal(kept, await ServerTreeAsync(pc, "Docs"));

        foreach (var file in Directory.EnumerateFiles(docs, "*", SearchOption.AllDirectories).Order().Take(150).ToList())
            File.Delete(file);
        await pc.RunNowAsync();

        Assert.Equal(0, await pc.LastStatAsync(job, "deleted"));
        var pending = Assert.Single((await pc.User.GetAsync($"/api/backup/jobs/{job}/pending-deletions")).EnumerateArray());
        Assert.Equal(150, pending.GetProperty("fileCount").GetInt32());
        Assert.Equal(kept, await ServerTreeAsync(pc, "Docs"));
    }

    [Fact]
    public async Task An_unmounted_source_deletes_nothing_and_is_reported()
    {
        await using var pc = await Pc.LinkedAsync(server, "unmounted");
        var docs = pc.Source("Docs", 10);
        var job = await pc.CreateJobAsync("Docs", docs);
        await pc.RunNowAsync();
        var copied = Pc.Tree(docs);

        Directory.Move(docs, docs + ".unmounted");
        await pc.RunNowAsync();

        var run = (await pc.RunsAsync(job))[0];
        Assert.Equal(0, run.GetProperty("stats").GetProperty("deleted").GetInt32());
        var issues = await pc.User.GetAsync($"/api/backup/runs/{run.GetProperty("id").GetGuid()}/issues");
        Assert.Contains(issues.GetProperty("items").EnumerateArray(), i => i.GetProperty("code").GetString() == "client_source_not_found");
        Assert.Equal(copied, await ServerTreeAsync(pc, "Docs"));
    }

    [Fact]
    public async Task Restores_a_folder_and_an_old_version()
    {
        await using var pc = await Pc.LinkedAsync(server, "restore");
        var docs = pc.Source("Docs", 6);
        File.WriteAllText(Path.Combine(docs, "a.txt"), "old content");
        await pc.CreateJobAsync("Docs", docs);
        await pc.RunNowAsync();
        File.WriteAllText(Path.Combine(docs, "a.txt"), "new content, longer");
        await pc.RunNowAsync();

        await pc.RunAsync(0, null, "restore", "Docs", "--to", "./r");
        Assert.Equal(Pc.Tree(docs), Pc.Tree(Path.Combine(pc.Home, "r")));

        var source = await ChildAsync(pc, pc.DeviceRoot, "Docs");
        var file = await ChildAsync(pc, source, "a.txt");
        var versions = await pc.User.GetAsync($"/api/nodes/{file}/versions");
        var old = (versions.ValueKind == JsonValueKind.Array ? versions : versions.GetProperty("items")).EnumerateArray()
            .Single(v => !v.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetGuid();
        await pc.RunAsync(0, null, "restore", "Docs/a.txt", "--version", old.ToString(), "--to", "./r2");

        Assert.Equal("old content", File.ReadAllText(Path.Combine(pc.Home, "r2", "a.txt")));
    }

    [Fact]
    public async Task A_forced_relink_stops_the_agent_until_it_links_again_keeping_device_and_index()
    {
        await using var pc = await Pc.LinkedAsync(server, "relink");
        var docs = pc.Source("Docs", 10);
        var job = await pc.CreateJobAsync("Docs", docs);
        await pc.RunNowAsync();

        await pc.User.PostAsync($"/api/devices/{pc.DeviceId}/force-relink");
        await pc.RunNowAsync(exit: 4);
        Assert.Contains("revincular", await pc.RunAsync(0, null, "status"));

        await pc.LinkAsync(relink: pc.DeviceId);
        File.WriteAllText(Path.Combine(docs, "after.txt"), "after relinking");
        await pc.RunNowAsync();

        Assert.Contains(pc.DeviceId.ToString(), await pc.RunAsync(0, null, "status"));
        Assert.Equal(1, await pc.LastStatAsync(job, "uploaded"));
    }

    [Fact]
    public async Task A_protocol_that_is_no_longer_supported_stops_syncing_and_asks_to_update()
    {
        using var proxy = new ProtocolProxy(server.Url);
        await using var pc = await Pc.LinkedAsync(server, "protocol", proxy.Url);
        var docs = pc.Source("Docs", 5);
        var job = await pc.CreateJobAsync("Docs", docs);
        await pc.RunNowAsync();

        proxy.Reject = true;
        File.WriteAllText(Path.Combine(docs, "after.txt"), "never uploaded");
        await pc.RunNowAsync(exit: 5);

        Assert.True(proxy.Rejected > 0);
        Assert.Single(await pc.RunsAsync(job));
        Assert.Contains("actualiz", await pc.RunAsync(0, null, "status"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_job_that_lost_backup_manage_is_not_run_and_the_others_continue()
    {
        await using var pc = await Pc.LinkedAsync(server, "permission");
        var space = await server.Root.PostAsync("/api/spaces",
            new { name = $"shared-{Guid.NewGuid():N}"[..20], ownerUserId = await RootIdAsync() });
        var target = space.GetProperty("rootNodeId").GetGuid();
        var entry = $"/api/nodes/{target}/acl/entries/user/{pc.User.UserId}";
        await server.Root.PutAsync(entry, new { allow = new[] { "read", "write", "backup.manage" } });
        var docs = pc.Source("Docs", 3);
        var mine = await pc.CreateJobAsync("Docs", docs);
        var shared = await pc.CreateJobAsync("Shared", pc.Source("Shared", 3), target);
        await pc.RunNowAsync();

        await server.Root.PutAsync(entry, new { allow = new[] { "read", "write" } });
        File.WriteAllText(Path.Combine(docs, "after.txt"), "still copied");
        var output = await pc.RunNowAsync(exit: 2);

        Assert.Contains("job_not_authorized", output);
        Assert.Single(await pc.RunsAsync(shared));
        Assert.Equal(2, (await pc.RunsAsync(mine)).Count);
        Assert.Equal(1, await pc.LastStatAsync(mine, "uploaded"));
    }

    private async Task<Guid> RootIdAsync() => (await server.Root.GetAsync("/api/me")).GetProperty("id").GetGuid();

    private static async Task<Guid> ChildAsync(Pc pc, Guid parent, string name) =>
        (await pc.User.ChildrenAsync(parent)).Single(c => c.GetProperty("name").GetString() == name).GetProperty("id").GetGuid();

    private static async Task<SortedDictionary<string, string>> ServerTreeAsync(Pc pc, string source) =>
        await pc.User.TreeAsync(await ChildAsync(pc, pc.DeviceRoot, source));
}
