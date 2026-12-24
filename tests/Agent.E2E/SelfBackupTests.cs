namespace DeviceCloud.Agent.E2E;

/// <summary>Issue 0215 (B3): a Job over the home folder of the user never takes what belongs to the agent, however it gets there.</summary>
public sealed partial class AgentScenarios
{
    [Fact]
    public async Task No_source_ever_uploads_the_folders_of_the_agent_however_it_reaches_them()
    {
        await using var pc = await Pc.LinkedAsync(server, "itself");
        File.WriteAllText(Path.Combine(pc.Home, "mine.txt"), "a file of the user");
        var docs = pc.Source("Docs", 2);
        var credential = Path.Combine(pc.Home, "config", "devicecloud-agent", "credential.json");
        Assert.True(File.Exists(credential));
        File.CreateSymbolicLink(Path.Combine(docs, "to-credential"), credential);
        Directory.CreateSymbolicLink(Path.Combine(docs, "to-state"), Path.Combine(pc.Home, "state"));
        var alias = Path.Combine(Host.Volume, $"dc-alias-{Guid.NewGuid():N}");
        Directory.CreateSymbolicLink(alias, pc.Home);
        try
        {
            await pc.CreateJobAsync("Home", pc.Home);
            // The agent folders through another path: a link in the middle of it, and a link at its end.
            await pc.CreateJobAsync("Aliased", Path.Combine(alias, "state", "devicecloud-agent"));
            await pc.CreateJobAsync("Around", Path.Combine(alias, "state"));
            await pc.CreateJobAsync("Link", alias);

            var run = await pc.RunRawAsync("run-now", "--wait");

            var tree = await pc.User.TreeAsync(pc.DeviceRoot);
            Assert.True(tree.ContainsKey("Home/mine.txt"), $"{run.Output}\n{string.Join('\n', tree.Keys)}");
            Assert.True(tree.ContainsKey("Home/Docs/f000.txt"), string.Join('\n', tree.Keys));
            Assert.All(tree.Keys, key => Assert.DoesNotMatch(@"credential|state\.db|agent\.lock|restore-.*\.jsonl|agent-\d+\.log|to-state/", key));
        }
        finally
        {
            File.Delete(alias);
        }
    }
}
