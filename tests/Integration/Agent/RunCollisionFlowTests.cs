using System.Net;
using System.Text;
using CsCheck;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>
/// Issues 0196 to 0198, against the real server and over several runs: names the server takes for the same one (case and NFC),
/// and links that fail when the plan is closed.
/// </summary>
public sealed partial class RunPlanningFlowTests
{
    [Theory]
    [InlineData("Foto.jpg", "foto.jpg")]
    [InlineData("cafe\u0301.txt", "caf\u00e9.txt")]
    [InlineData("Dir/a.txt", "dir/a.txt")]
    public async Task A_rename_the_server_does_not_see_never_takes_the_file_to_the_trash(string from, string to)
    {
        await using var w = await StartAsync(files: 1);
        w.Write(from, "the photo");
        await w.ExecuteAsync();

        w.Files.Move(At(from), At(to));
        for (var run = 0; run < 3; run++)
        {
            await w.ExecuteAsync();
            Assert.Equal("the photo", Assert.Contains(KeyOf(to), await w.ServerFilesAsync()));
        }

        var entry = Assert.Single(await w.IndexAsync(), e => KeyOf(e.RelativePath) == KeyOf(to));
        Assert.Equal((to, IndexEntryState.Confirmed), (entry.RelativePath, entry.State));
    }

    [Fact]
    public async Task Of_two_names_that_collide_only_the_confirmed_one_is_copied_and_deleting_one_keeps_the_node()
    {
        await using var w = await StartAsync(files: 1);
        w.Write("a.txt", "lower");
        await w.ExecuteAsync();

        // "A.txt" goes first by ordinal order, but "a.txt" is the one the server already holds.
        w.Write("A.txt", "upper, longer");
        for (var run = 0; run < 3; run++)
        {
            await w.ExecuteAsync();
            Assert.Equal("lower", Assert.Contains("A.TXT", await w.ServerFilesAsync()));
        }

        w.Files.Remove(At("a.txt"));
        await w.ExecuteAsync();
        await w.ExecuteAsync();
        Assert.Equal("upper, longer", Assert.Contains("A.TXT", await w.ServerFilesAsync()));
    }

    [Fact]
    public async Task Of_two_new_names_that_collide_the_first_by_ordinal_order_is_copied_every_time()
    {
        await using var w = await StartAsync(files: 1);
        w.Write("Dir/x.txt", "first");
        w.Write("dir/x.txt", "second one");
        for (var run = 0; run < 3; run++)
        {
            await w.ExecuteAsync();
            Assert.Equal("first", Assert.Contains("DIR/X.TXT", await w.ServerFilesAsync()));
        }

        w.Files.Remove(At("dir/x.txt"));
        await w.ExecuteAsync();
        await w.ExecuteAsync();
        Assert.Equal("first", Assert.Contains("DIR/X.TXT", await w.ServerFilesAsync()));
    }

    [Fact]
    public async Task A_link_that_fails_at_the_close_is_not_taken_as_copied()
    {
        await using var w = await StartAsync(files: 1);
        await w.ExecuteAsync();
        w.Write("copy.txt", "content 0");
        var docs = (await w.ChildrenAsync((await w.JobAsync()).DeviceRootNodeId))["Docs"];
        w.Proxy.BeforeClose = async () =>
        {
            w.Proxy.BeforeClose = null;
            var created = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{docs}/folders", new { name = "copy.txt" }, w.Pwa);
            Assert.True(created.IsSuccessStatusCode, created.StatusCode.ToString());
        };

        var outcome = await w.ExecuteAsync();

        Assert.Contains(outcome.Report!.Issues, i => i.Path == "Docs/copy.txt");
        Assert.Equal(IndexEntryState.Pending, Assert.Single(await w.IndexAsync(), e => e.RelativePath == "copy.txt").State);
    }

    [Fact]
    public async Task The_file_left_out_by_a_name_collision_is_reported_and_the_linked_one_is_confirmed()
    {
        await using var w = await StartAsync(files: 1);
        await w.ExecuteAsync();
        w.Write("COPY.txt", "content 0");
        w.Write("copy.txt", "something else");

        var outcome = await w.ExecuteAsync();

        var issue = Assert.Single(outcome.Report!.Issues);
        Assert.Equal(("Docs/copy.txt", ClientIssueCodes.NameConflict), (issue.Path, issue.Code));
        Assert.Equal(IndexEntryState.Confirmed, Assert.Single(await w.IndexAsync(), e => e.RelativePath == "COPY.txt").State);
    }

    [Fact]
    public async Task When_the_file_that_won_a_name_collision_goes_the_other_one_is_uploaded()
    {
        await using var w = await StartAsync(files: 1);
        w.Write("F0.txt", "the winner");
        await w.ExecuteAsync();
        w.Files.Remove(At("F0.txt"));

        await w.ExecuteAsync();

        // Its mtime is older than the winner's, so the server keeps it in the history (storage.md 2.4).
        Assert.Contains("content 0", (await w.ServerHistoryAsync())["F0.TXT"]);
    }

    private enum Op { Write, Delete, Rename }

    /// <summary>After any sequence of changes, each file without a collision is in the server with its content.</summary>
    [Fact]
    public void Whatever_is_created_edited_renamed_and_deleted_no_living_file_is_lost()
    {
        string[] names = ["f0.txt", "F0.txt", "cafe\u0301.txt", "caf\u00e9.txt", "Dir/c.txt", "dir/c.txt"];
        var step = Gen.Select(Gen.Int[0, 4].Select(i => i < 2 ? Op.Write : i == 2 ? Op.Delete : Op.Rename), Gen.Int[0, names.Length - 1].Select(i => names[i]), Gen.Int[0, names.Length - 1].Select(i => names[i]), Gen.Int[0, 3]);
        step.Array[1, 4].Array[2, 4].Sample(rounds => CheckAsync(rounds).GetAwaiter().GetResult(), iter: 1, threads: 1);
    }

    private async Task CheckAsync((Op Op, string Name, string Other, int Content)[][] rounds)
    {
        await using var w = await StartAsync(files: 1);
        var local = new Dictionary<string, string>(StringComparer.Ordinal) { ["f0.txt"] = "content 0" };
        foreach (var round in rounds)
        {
            foreach (var (op, name, other, content) in round)
            {
                if (op == Op.Write)
                {
                    local[name] = $"{name} {new string('x', content)}";
                    w.Write(name, local[name]);
                }
                else if (op == Op.Delete && local.Remove(name))
                    w.Files.Remove(At(name));
                else if (op == Op.Rename && !local.ContainsKey(other) && local.Remove(name, out var moved))
                {
                    w.Files.Move(At(name), At(other));
                    local[other] = moved;
                }
            }

            // Twice: what one run leaves in the index must not make the next one remove anything.
            for (var run = 0; run < 2; run++)
            {
                await w.ExecuteAsync();
                // The history, not only the current Version: a content with an older mtime does not become current.
                var server = await w.ServerHistoryAsync();
                foreach (var group in local.GroupBy(f => KeyOf(f.Key)))
                {
                    var found = Assert.Contains(group.Key, server);
                    Assert.Contains(group, f => found.Contains(f.Value));
                }
            }
        }
    }

    private static LocalPath At(string name) => new($"{Folder}/{name}");

    private static string KeyOf(string path) => path.Normalize(NormalizationForm.FormC).ToUpperInvariant();

    private sealed partial class World
    {
        /// <summary>The living files of the source in the destination: the key of their path and their current content.</summary>
        public async Task<IReadOnlyDictionary<string, string>> ServerFilesAsync() =>
            (await ServerHistoryAsync(currentOnly: true)).ToDictionary(f => f.Key, f => f.Value.Single(), StringComparer.Ordinal);

        /// <summary>The living files of the source in the destination: the key of their path and the contents of their Versions.</summary>
        public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ServerHistoryAsync(bool currentOnly = false)
        {
            var found = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var root = await ChildrenAsync((await JobAsync()).DeviceRootNodeId);
            if (root.TryGetValue("Docs", out var docs))
                await WalkAsync(docs, "");
            return found;

            async Task WalkAsync(Guid folder, string prefix)
            {
                var response = await SendAsync(Host, HttpMethod.Get, $"/api/nodes/{folder}/children?limit=100", null, Pwa);
                foreach (var node in (await JsonAsync(response)).GetProperty("items").EnumerateArray().ToList())
                {
                    var id = node.GetProperty("id").GetGuid();
                    var path = prefix + node.GetProperty("name").GetString();
                    if (node.GetProperty("kind").GetString() == "folder")
                    {
                        await WalkAsync(id, path + "/");
                        continue;
                    }

                    var queries = new List<string> { "" };
                    if (!currentOnly)
                    {
                        var versions = await SendAsync(Host, HttpMethod.Get, $"/api/nodes/{id}/versions", null, Pwa);
                        queries = [.. (await JsonAsync(versions)).EnumerateArray().Select(v => $"?versionId={v.GetProperty("id").GetGuid()}")];
                    }

                    var contents = new List<string>();
                    foreach (var query in queries)
                    {
                        var content = await SendAsync(Host, HttpMethod.Get, $"/api/nodes/{id}/content{query}", null, Pwa);
                        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
                        contents.Add(Encoding.UTF8.GetString(await content.Content.ReadAsByteArrayAsync()));
                    }

                    found.Add(KeyOf(path), contents);
                }
            }
        }
    }
}
