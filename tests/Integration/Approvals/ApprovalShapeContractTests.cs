using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>
/// Contract of every <see cref="IApprovalOperation"/> of the container, with the real output of <c>PrepareAsync</c> and
/// <c>DescribeAsync</c>. The shapes are also written to <c>tests/Unit/Approvals/approval-shapes.json</c>, which the PWA reads.
/// </summary>
public sealed partial class ApprovalShapeContractTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Regenerate = "UPDATE_APPROVAL_SHAPES";

    private sealed record Case(string Name, string Operation, CurrentPrincipal Requester, CurrentPrincipal Approver, object Parameters, params string[] AiTexts);

    [Fact]
    public async Task Every_operation_gives_a_shape_the_PWA_knows_and_keeps_the_text_of_the_AI_apart()
    {
        var database = $"shapes_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        await using var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        var cases = await CasesAsync(host);

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var operations = scope.ServiceProvider.GetServices<IApprovalOperation>().ToDictionary(o => o.Operation);
        var missing = operations.Keys.Except(cases.Select(c => c.Operation)).Order().ToArray();
        Assert.True(missing.Length == 0, $"Operations without a case in this test: {string.Join(", ", missing)}");

        var failures = new List<string>();
        var shapes = new JsonArray();
        foreach (var c in cases)
        {
            var operation = operations[c.Operation];
            var parameters = JsonSerializer.SerializeToElement(c.Parameters);
            var prepared = await operation.PrepareAsync(c.Requester, parameters, CancellationToken.None);
            if (prepared is not ApprovalPreparation.Ok ok)
            {
                failures.Add($"{c.Name}: {prepared}");
                continue;
            }

            var view = (await operation.DescribeAsync(c.Approver, parameters, CancellationToken.None)).Content;
            Check(c, ok, view, failures);
            shapes.Add(new JsonObject
            {
                ["name"] = c.Name,
                ["operation"] = c.Operation,
                ["summary"] = ok.Summary,
                ["aiText"] = ok.AiText is { } ai ? JsonNode.Parse(ai.ToJson().GetRawText()) : null,
                ["view"] = JsonNode.Parse(view.GetRawText()),
            });
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
        CompareWithFile(new JsonObject { ["cases"] = shapes });
    }

    private static void Check(Case c, ApprovalPreparation.Ok ok, JsonElement view, List<string> failures)
    {
        void Fail(string what) => failures.Add($"{c.Name}: {what}");

        var aiText = new List<string>();
        if (ok.AiText is { } text)
        {
            foreach (var entry in text.ToJson().EnumerateArray())
            {
                if (string.Join(",", entry.EnumerateObject().Select(p => p.Name)) != "label,value") Fail($"aiText entry {entry}");
                aiText.AddRange([entry.GetProperty("label").GetString()!, entry.GetProperty("value").GetString()!]);
            }
        }

        foreach (var property in view.EnumerateObject())
        {
            var fields = property.Name switch
            {
                "targets" => "role kind name path fileCount sizeBytes",
                "principal" => "type name displayName exists",
                "permissions" => "allow deny",
                "content" => "size sha256 preview previewTruncated",
                "newReaders" => "userName displayName",
                "details" => "label value",
                "warnings" => "",
                _ => null,
            };
            if (fields is null)
            {
                Fail($"unknown section '{property.Name}'");
                continue;
            }

            var items = property.Value.ValueKind == JsonValueKind.Array ? property.Value.EnumerateArray().ToArray() : [property.Value];
            foreach (var item in items.Where(i => i.ValueKind == JsonValueKind.Object))
                foreach (var field in item.EnumerateObject().Where(f => !fields.Split(' ').Contains(f.Name)))
                    Fail($"unknown field '{property.Name}.{field.Name}'");
        }

        var viewStrings = Strings(view).ToList();
        foreach (var value in viewStrings.Concat(aiText).Append(ok.Summary))
            if (value.Any(ch => ch != '\n' && char.GetUnicodeCategory(ch) is UnicodeCategory.Control or UnicodeCategory.Format))
                Fail($"control, bidi or zero width character in '{value}'");

        foreach (var sent in c.AiTexts.Select(t => DisplayText.Clean(t, int.MaxValue)))
        {
            if (!viewStrings.Concat(aiText).Any(v => v.Contains(sent, StringComparison.Ordinal)))
                Fail($"the text '{sent}' of the AI is not shown");
            if (ok.Summary.Contains(sent, StringComparison.OrdinalIgnoreCase))
                Fail($"the text '{sent}' of the AI is in the summary '{ok.Summary}'");
        }
    }

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Strings(p.Value)),
        _ => [],
    };

    private static void CompareWithFile(JsonObject shapes)
    {
        var json = shapes.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        // Ids and instants change with every run: they are numbered by appearance and fixed.
        var ids = new Dictionary<string, string>();
        json = Ids().Replace(json, m =>
        {
            if (!ids.TryGetValue(m.Value, out var fixedId))
                ids[m.Value] = fixedId = $"00000000-0000-0000-0000-{ids.Count + 1:D12}";
            return fixedId;
        });
        json = Instants().Replace(json, m => m.Value.Contains('T') ? "2030-01-01T00:00:00Z" : "2030-01-01 00:00").ReplaceLineEndings("\n") + "\n";

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DeviceCloud.slnx")))
            directory = directory.Parent;
        var path = Path.Combine(directory!.FullName, "tests", "Unit", "Approvals", "approval-shapes.json");

        if (Environment.GetEnvironmentVariable(Regenerate) is not null)
        {
            Assert.True(Environment.GetEnvironmentVariable("CI") is null, $"{Regenerate} cannot be used in CI.");
            File.WriteAllText(path, json);
        }

        Assert.True(File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings("\n") == json,
            $"The shapes changed. If it is intended, run this test with {Regenerate}=1 and commit {path}.");
    }

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex Ids();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:\d{2})?")]
    private static partial Regex Instants();

    private static JsonElement Items(JsonElement body) => body.ValueKind == JsonValueKind.Array ? body : body.GetProperty("items");

    private static async Task<IReadOnlyList<Case>> CasesAsync(OidcTestHost host)
    {
        var rootUser = (await SeedUserAsync(host, "root", IdentityRole.Superadmin)).Value;
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        await SeedUserAsync(host, "pablo", IdentityRole.User);
        var admin = await LoginAsync(host, "root");
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia }, admin);
        var root = (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid();
        var bearer = await LoginAsync(host, "lucia");

        async Task<Guid> PostIdAsync(string path, object body)
        {
            var response = await SendAsync(host, HttpMethod.Post, path, body, bearer);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await JsonAsync(response)).GetProperty("id").GetGuid();
        }

        async Task<JsonElement> GetAsync(string path)
        {
            var response = await SendAsync(host, HttpMethod.Get, path, null, bearer);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await JsonAsync(response);
        }

        var photos = await PostIdAsync($"/api/nodes/{root}/folders", new { name = "Fotos" });
        var shared = await PostIdAsync($"/api/nodes/{root}/folders", new { name = "Compartido" });
        var old = await PostIdAsync($"/api/nodes/{root}/folders", new { name = "Viejo" });
        var grant = await SendAsync(host, HttpMethod.Put, $"/api/nodes/{shared}/acl/entries/user/{(await SeedUserAsync(host, "marta", IdentityRole.User)).Value}",
            new { allow = new[] { "read" }, deny = Array.Empty<string>() }, bearer);
        Assert.True(grant.IsSuccessStatusCode, await grant.Content.ReadAsStringAsync());

        string[] actions = ["read", "write", "delete", "restore", "move", "history"];
        var token = await PostIdAsync("/api/tokens",
            new { name = "asistente", kind = "ai", scopeNodeIds = new[] { root }, scopeActions = actions, expiresAt = DateTimeOffset.UtcNow.AddDays(30) });
        var ai = new CurrentPrincipal(PrincipalType.Token, token, lucia, GlobalRole.User, new TokenScope([root], actions), null, null)
        { TokenKind = TokenCredentialKind.Ai };
        var owner = new CurrentPrincipal(PrincipalType.User, lucia, lucia, GlobalRole.User, null, null, null);
        var superadmin = new CurrentPrincipal(PrincipalType.User, rootUser, rootUser, GlobalRole.Superadmin, null, null, null);
        var adminAi = ai with { UserId = rootUser, Role = GlobalRole.Superadmin };

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<WriteInlineFile>();
        foreach (var content in (string[])["uno", "dos"])
            await writer.WriteAsync(ai, new InlineWriteRequest(photos, "notas.txt", NamePolicy.AddVersion), Encoding.UTF8.GetBytes(content),
                confirm: true, null, CancellationToken.None);
        var file = Items(await GetAsync($"/api/nodes/{photos}/children"))[0].GetProperty("id").GetGuid();
        var versions = Items(await GetAsync($"/api/nodes/{file}/versions")).EnumerateArray()
            .Single(v => !v.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetGuid();

        var operations = scope.ServiceProvider.GetServices<IApprovalOperation>().ToDictionary(o => o.Operation);
        async Task RunAsync(string name, object parameters)
        {
            var done = await operations[name].ExecuteAsync(owner, JsonSerializer.SerializeToElement(parameters), CancellationToken.None);
            Assert.True(done is ApprovalExecution.Succeeded, $"{name}: {done}");
        }

        await RunAsync("storage.trash_node", new { nodeId = old });
        var device = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var deviceBearer = await host.MintAsync("device", userId: lucia, deviceId: device);
        object Definition(string name, string source) => new
        {
            deviceId = device,
            name,
            targetFolderId = root,
            sources = new[] { new { name = source, clientPath = "/storage/emulated/0/DCIM" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid" },
        };
        await RunAsync("backup.create_job", Definition("Cámara", "DCIM"));
        var jobId = (await GetAsync($"/api/backup/jobs?deviceId={device}"))[0].GetProperty("id").GetGuid();
        var open = new HttpRequestMessage(HttpMethod.Post, "/api/backup/runs") { Content = System.Net.Http.Json.JsonContent.Create(new { jobId, trigger = "manual" }) };
        open.Headers.Authorization = new("Bearer", deviceBearer);
        open.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        var run = await host.SecureClient().SendAsync(open);
        Assert.True(run.IsSuccessStatusCode, $"run {(int)run.StatusCode} {await run.Content.ReadAsStringAsync()}");
        var runId = (await JsonAsync(run)).GetProperty("id").GetGuid();

        var sha = Convert.ToHexStringLower(SHA256.HashData("uno"u8));
        const string Hostile = "mal\u202Eo\u200Bso";
        object Ace(bool remove, string principal)
        {
            var parameters = new Dictionary<string, object>
            {
                ["nodeId"] = photos,
                ["principal"] = new { type = "user", name = principal },
                ["remove"] = remove,
            };
            if (!remove) (parameters["allow"], parameters["deny"]) = (new[] { "read" }, Array.Empty<string>());
            return parameters;
        }

        return
        [
            new("move", "storage.move_node", ai, owner, new { nodeId = photos, newParentId = shared }),
            new("rename", "storage.move_node", ai, owner, new { nodeId = photos, newName = "Vacaciones" }, "Vacaciones"),
            new("trash", "storage.trash_node", ai, owner, new { nodeId = photos }),
            new("delete_version", "storage.delete_version", ai, owner, new { nodeId = file, versionId = versions }),
            new("purge", "storage.purge_trashed_node", ai, owner, new { nodeId = old }),
            new("write", "storage.write_inline_file", ai, owner,
                new { parentId = photos, name = "lista.txt", sha256 = sha, size = 3, onConflict = "fail" }, "lista.txt"),
            new("write_hostile", "storage.write_inline_file", ai, owner,
                new { parentId = photos, name = Hostile + ".txt", sha256 = sha, size = 3, onConflict = "fail" }, Hostile + ".txt"),
            new("restore", "storage.restore_version", ai, owner, new { nodeId = file, versionId = versions }),
            new("issue_token", "identity.issue_token", ai, owner,
                new { name = "lector", kind = "ai", scopeNodeIds = new[] { photos }, scopeActions = new[] { "read" }, expiresAt = DateTimeOffset.UtcNow.AddDays(7) }, "lector"),
            new("issue_token_hostile", "identity.issue_token", ai, owner,
                new { name = Hostile, kind = "ai", scopeNodeIds = new[] { photos }, scopeActions = new[] { "read" }, expiresAt = DateTimeOffset.UtcNow.AddDays(7) }, Hostile),
            new("create_user", "identity.manage_user", adminAi, superadmin,
                new { operation = "create", userName = "nuevo", displayName = "Persona Nueva" }, "nuevo", "Persona Nueva"),
            new("deactivate_user", "identity.manage_user", adminAi, superadmin, new { operation = "deactivate", userName = "pablo" }, "pablo"),
            // The clientPath of a source is not listed as text of the AI: the summary shows it on purpose (backup.md, N5).
            new("create_job", "backup.create_job", ai, owner, Definition("Documentos", "Papeles"), "Documentos", "Papeles"),
            new("create_job_hostile", "backup.create_job", ai, owner, Definition(Hostile, "Otros"), Hostile),
            new("update_job", "backup.update_job", ai, owner, new { jobId, revision = 1, name = "Carrete" }, "Carrete"),
            new("delete_job", "backup.delete_job", ai, owner, new { jobId }),
            new("cancel_run", "backup.cancel_run", ai, owner, new { runId }),
            new("set_ace", "authorization.set_ace", ai, owner, Ace(false, "pablo"), "pablo"),
            new("set_ace_hostile", "authorization.set_ace", ai, owner, Ace(false, Hostile), Hostile),
            new("remove_ace", "authorization.remove_ace", ai, owner, Ace(true, "marta"), "marta"),
        ];
    }
}
