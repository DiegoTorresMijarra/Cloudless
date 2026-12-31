using System.Text;
using System.Text.Json;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using StorageNode = DeviceCloud.Storage.Domain.Node;
using StorageNodeId = DeviceCloud.Storage.Domain.NodeId;
using StorageNodeKind = DeviceCloud.Storage.Domain.NodeKind;
using StorageNodeName = DeviceCloud.Storage.Domain.NodeName;
using World = DeviceCloud.Integration.Tests.Mcp.McpDestructiveToolsTests.World;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0285: <c>write_file</c> and <c>restore_version</c> with the client of the SDK and a real approval.</summary>
public sealed class McpWriteToolsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string NoMrtr = "2025-11-25";
    private const string Secret = "zanahoria-secreta-7431";
    private static readonly string[] Writer = ["read", "write"];
    private static readonly string[] Restorer = ["read", "history", "restore"];

    [Fact]
    public async Task A_new_file_is_created_without_asking_authored_by_the_Token()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: false, actions: Writer);

        var result = await ai.CallToolAsync("write_file", Write(w.Folder, "resumen.md", new string('x', 3 * 1024)));

        Assert.True(result.IsError != true, Raw(result));
        Assert.Equal("resumen.md", Text(result, "finalName"));
        Assert.True(result.StructuredContent!.Value.GetProperty("isCurrent").GetBoolean());
        Assert.Equal(1, await w.VersionsAsync(result.StructuredContent!.Value.GetProperty("nodeId").GetGuid()));
        Assert.Contains("Token", await w.AuditPrincipalsAsync("storage.version.created"));
        Assert.Empty(w.Asked);
        Assert.Equal(0, await w.RequestsAsync());
    }

    [Fact]
    public async Task The_name_policies_fail_keep_both_or_add_a_Version_without_asking()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: false, actions: Writer);

        var conflict = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", "x"));
        var both = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", "x", "keep_both"));
        var version = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", "contenido nuevo 3", "new_version"));

        Assert.Equal("name_conflict", Text(conflict, "code"));
        Assert.Equal("a (1).txt", Text(both, "finalName"));
        Assert.True(version.IsError != true, Raw(version));
        Assert.Equal(3, await w.VersionsAsync(w.File));
        Assert.Empty(w.Asked);
    }

    [Fact]
    public async Task Base64_writes_the_decoded_bytes()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: false, actions: Writer);

        var result = await ai.CallToolAsync("write_file", Write(w.Folder, "raw.bin", Convert.ToBase64String([0, 255, 1, 2, 3]), encoding: "base64"));

        Assert.True(result.IsError != true, Raw(result));
        var node = result.StructuredContent!.Value.GetProperty("nodeId").GetGuid();
        var versions = await SendAsync(w.Mcp.Host, HttpMethod.Get, $"/api/nodes/{node}/versions", null, w.Bearer);
        Assert.Contains("\"size\":5", await versions.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("utf8", 1048577, "content_too_large")]
    [InlineData("base64", 1048577, "content_too_large")]
    [InlineData("base64", -1, "invalid_content")]
    public async Task Content_over_the_limit_or_malformed_stores_nothing(string encoding, int length, string code)
    {
        await using var w = await WorldAsync(settings: new() { ["Mcp:WriteFile:MaxBytes"] = "1048576" });
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Writer);
        var content = length switch
        {
            -1 => "no es base64!",
            _ => encoding == "base64" ? Convert.ToBase64String(new byte[length]) : new string('x', length),
        };
        var blobs = await w.BlobsAsync();

        var result = await ai.CallToolAsync("write_file", Write(w.Folder, "big.bin", content, encoding: encoding));

        Assert.Equal(code, Text(result, "code"));
        Assert.Equal(blobs, await w.BlobsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_write_that_would_lose_a_Version_asks_first(bool confirm)
    {
        await using var w = await WorldAsync();
        await PolicyAsync(w, new { enabled = true, maxVersions = 1, confirm = true });
        var ai = await w.ClientAsync(oob: false, confirm, actions: Writer);
        var blobs = await w.BlobsAsync();

        var result = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", "nuevo", "new_version"));

        Assert.Equal(["Se perderá 1 Versión anterior de «a.txt»"], w.Asked);
        if (confirm)
        {
            Assert.True(result.IsError != true, Raw(result));
            Assert.Equal(w.File, result.StructuredContent!.Value.GetProperty("nodeId").GetGuid());
            Assert.Equal(blobs + 1, await w.BlobsAsync());
        }
        else
        {
            Assert.Equal("cancelled_by_user", Text(result, "status"));
            Assert.Equal(blobs, await w.BlobsAsync());
        }

        // Retention purges later: the Version that will be lost is still listed.
        Assert.Equal(confirm ? 3 : 2, await w.VersionsAsync(w.File));
        Assert.Equal(confirm, (await w.AllAuditAsync()).Contains(Sha("nuevo"), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, NoMrtr)]
    public async Task Without_MRTR_a_replacement_waits_for_approval_and_the_parameters_carry_only_hash_and_size(bool oob, string? protocol)
    {
        await using var w = await WorldAsync();
        await PolicyAsync(w, new { enabled = false, confirm = true });
        var ai = await w.ClientAsync(oob, confirm: true, actions: Writer, protocol: protocol);

        var asked = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", Secret, "new_version"));
        var second = await ai.CallToolAsync("write_file", Write(w.Folder, "b.txt", "otro", "new_version"));
        var third = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", "tercero", "new_version"));

        Assert.True(asked.IsError != true, Raw(asked));
        Assert.Equal("approval_required", Text(asked, "status"));
        Assert.Equal("approval_required", Text(second, "status"));
        Assert.Equal("write_too_many_pending", Text(third, "code"));
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        var detail = await w.DetailAsync(id);
        Assert.Equal("Sustituir el contenido de «a.txt»: la carpeta no guarda Versiones y el contenido actual se perderá",
            detail.GetProperty("summary").GetString());
        Assert.Contains(Sha(Secret), detail.GetRawText());
        Assert.DoesNotContain(Secret, await w.AllAuditAsync());
        Assert.Equal(2, await w.VersionsAsync(w.File));

        await w.ApproveAsync(id);

        var done = await w.DetailAsync(id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        Assert.Contains(Sha(Secret), await w.AuditDetailsAsync("storage.version.created"));
    }

    [Fact]
    public async Task A_refused_write_stores_no_Blob()
    {
        await using var w = await WorldAsync();
        await PolicyAsync(w, new { enabled = false, confirm = true });
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: Writer);
        var start = await w.BlobsAsync();
        var r1 = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", "contenido nuevo 1", "new_version"));
        var r2 = await ai.CallToolAsync("write_file", Write(w.Folder, "b.txt", "contenido nuevo 2", "new_version"));
        var blobs = await w.BlobsAsync();
        Assert.Equal(start + 2, blobs);

        var third = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", "contenido nuevo 3", "new_version"));

        Assert.Equal("write_too_many_pending", Text(third, "code"));
        Assert.Equal(blobs, await w.BlobsAsync());
    }

    [Fact]
    public async Task Asking_and_cancelling_in_a_loop_stops_at_twenty_for_that_credential_only()
    {
        await using var w = await WorldAsync(settings: new() { ["Mcp:RateLimit:ExpensiveCallsPerMinute"] = "200" });
        await PolicyAsync(w, new { enabled = false, confirm = true });
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: Writer);
        for (var i = 0; i < 20; i++)
        {
            var asked = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", $"intento {i}", "new_version"));
            Assert.Equal("approval_required", Text(asked, "status"));
            await ai.CallToolAsync("cancel_approval",
                new Dictionary<string, object?> { ["approvalId"] = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid() });
        }

        var blobs = await w.BlobsAsync();

        var refused = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", "uno más", "new_version"));
        var other = await (await w.ClientAsync(oob: true, confirm: true, actions: Writer))
            .CallToolAsync("write_file", Write(w.Folder, "a.txt", "otra credencial", "new_version"));

        Assert.Equal("write_too_many_pending", Text(refused, "code"));
        Assert.Equal("approval_required", Text(other, "status"));
        Assert.Equal(blobs + 1, await w.BlobsAsync());
    }

    [Theory]
    [InlineData("delete_node", """{"nodeId":"\ud800"}""")]
    [InlineData("create_folder", """{"parentId":"\ud800","name":"x"}""")]
    [InlineData("get_approval", """{"approvalId":"\ud800"}""")]
    [InlineData("write_file", """{"parentId":"11111111-1111-1111-1111-111111111111","name":"x.txt","content":"\ud800"}""")]
    public async Task A_lone_surrogate_is_refused_as_invalid_arguments_and_audited(string tool, string arguments)
    {
        await using var w = await WorldAsync();
        var secret = await w.TokenAsync(oob: true, actions: ["read", "write", "delete"]);
        var before = await w.AuditCountAsync("mcp.tool.called");

        var answer = await w.RawCallAsync(secret, tool, arguments);

        Assert.Contains("invalid_arguments", answer);
        Assert.Equal(before + 1, await w.AuditCountAsync("mcp.tool.called"));
    }

    [Fact]
    public async Task A_replacement_with_MRTR_says_that_the_current_content_is_lost()
    {
        await using var w = await WorldAsync();
        await PolicyAsync(w, new { enabled = false, confirm = true });
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Writer);

        var result = await ai.CallToolAsync("write_file", Write(w.Folder, "a.txt", "nuevo", "new_version"));

        Assert.True(result.IsError != true, Raw(result));
        Assert.Equal(["Sustituir el contenido de «a.txt»: la carpeta no guarda Versiones y el contenido actual se perderá"], w.Asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_version_asks_only_if_something_would_be_lost(bool lossy)
    {
        await using var w = await WorldAsync();
        if (lossy)
            await PolicyAsync(w, new { enabled = true, maxVersions = 1, confirm = true });
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Restorer);

        var result = await ai.CallToolAsync("restore_version", Version(w.File, w.Old));

        Assert.True(result.IsError != true, Raw(result));
        Assert.Equal(w.File, result.StructuredContent!.Value.GetProperty("nodeId").GetGuid());
        Assert.NotEqual(w.Old, result.StructuredContent!.Value.GetProperty("versionId").GetGuid());
        Assert.Equal(3, await w.VersionsAsync(w.File));
        Assert.Equal(lossy ? ["Restaurar una Versión anterior de «a.txt» de «Casa»: se perderá 1 Versión anterior"] : (string[])[], w.Asked);
    }

    [Fact]
    public async Task Restore_version_out_of_band_is_executed_when_approved_and_refuses_what_it_cannot_do()
    {
        await using var w = await WorldAsync();
        await PolicyAsync(w, new { enabled = true, maxVersions = 1, confirm = true });
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: Restorer);

        var current = await ai.CallToolAsync("restore_version", Version(w.File, w.Current));
        var unknown = await ai.CallToolAsync("restore_version", Version(w.File, Guid.NewGuid()));
        var denied = await (await w.ClientAsync(oob: true, confirm: true, actions: ["read"])).CallToolAsync("restore_version", Version(w.File, w.Old));
        var unreadable = await (await w.ClientAsync(oob: true, confirm: true, actions: Restorer, scope: w.Other))
            .CallToolAsync("restore_version", Version(w.File, w.Old));
        var asked = await ai.CallToolAsync("restore_version", Version(w.File, w.Old));

        Assert.Equal(("version_already_current", "version_not_found", "node_action_denied", "node_not_found"),
            (Text(current, "code"), Text(unknown, "code"), Text(denied, "code"), Text(unreadable, "code")));
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        await w.ApproveAsync(id);
        var done = await w.DetailAsync(id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
    }

    [Fact]
    public async Task Nothing_is_written_or_restored_under_a_DeviceRoot_however_deep()
    {
        await using var w = await WorldAsync();
        var phone = await AddAsync(w, w.Root, "Portátil", StorageNodeKind.DeviceRoot, Guid.NewGuid());
        var deep = await AddAsync(w, await AddAsync(w, phone, "Documentos", StorageNodeKind.Folder), "Sub", StorageNodeKind.Folder);
        var moved = await SendAsync(w.Mcp.Host, HttpMethod.Patch, $"/api/nodes/{w.File}", new { parentId = deep }, w.Bearer);
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "write", "history", "restore"]);
        var blobs = await w.BlobsAsync();

        var write = await ai.CallToolAsync("write_file", Write(deep, "n.txt", "x"));
        var restore = await ai.CallToolAsync("restore_version", Version(w.File, w.Old));

        Assert.Equal(("device_root_read_only_for_ai", "device_root_read_only_for_ai"), (Text(write, "code"), Text(restore, "code")));
        Assert.Equal(blobs, await w.BlobsAsync());
        Assert.Equal(2, await w.VersionsAsync(w.File));

        // Q159 (a): nor is anything created, renamed or moved there, from it or into it. The PWA moved the File there above.
        var outside = await AddAsync(w, w.Root, "Suelta", StorageNodeKind.Folder);
        var tree = await w.ClientAsync(oob: false, confirm: true, actions: ["read", "write", "move"]);
        var refused = new[]
        {
            await tree.CallToolAsync("create_folder", new Dictionary<string, object?> { ["parentId"] = deep, ["name"] = "Nueva" }),
            await tree.CallToolAsync("move_node", new Dictionary<string, object?> { ["nodeId"] = w.File, ["newName"] = "otro.txt" }),
            await tree.CallToolAsync("move_node", new Dictionary<string, object?> { ["nodeId"] = w.File, ["newParentId"] = w.Root }),
            await tree.CallToolAsync("move_node", new Dictionary<string, object?> { ["nodeId"] = outside, ["newParentId"] = deep }),
        };

        Assert.All(refused, r => Assert.Equal("device_root_read_only_for_ai", Text(r, "code")));
        Assert.Empty(w.Asked);
    }

    [Fact]
    public async Task A_busy_storage_answers_a_write_as_it_answers_a_read()
    {
        var hook = new DeviceCloud.Integration.Tests.Storage.ScriptedLockHook();
        await using var w = await WorldAsync(configure: s => s.AddSingleton<DeviceCloud.Storage.Infrastructure.Persistence.IStorageLockHook>(hook));
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Writer);
        hook.OnLock = (_, _, _) => throw new StorageBusyException("forced");

        var busy = await ai.CallToolAsync("write_file", Write(w.Folder, "busy.txt", "x"));

        Assert.True(busy.StructuredContent!.Value.TryGetProperty("retryAfterSeconds", out var after) && after.ValueKind == JsonValueKind.Number, Raw(busy));
        Assert.Equal(("storage_busy", 5), (Text(busy, "code"), after.GetInt32()));
    }

    [Fact]
    public async Task A_folder_in_the_trash_and_the_quota_refuse_the_write_with_their_data()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Writer);
        var usage = await JsonAsync(await SendAsync(w.Mcp.Host, HttpMethod.Get, "/api/me/storage", null, w.Bearer));
        var quota = await SendAsync(w.Mcp.Host, HttpMethod.Put, $"/api/admin/users/{w.User}/quota",
            new { quotaBytes = usage.GetProperty("usedBytes").GetInt64() + 1024 }, await LoginAsync(w.Mcp.Host, "root"));
        Assert.True(quota.IsSuccessStatusCode, await quota.Content.ReadAsStringAsync());

        var full = await ai.CallToolAsync("write_file", Write(w.Folder, "q.txt", new string('q', 2048)));
        await w.TrashAsync(w.Folder);
        var trashed = await ai.CallToolAsync("write_file", Write(w.Folder, "n.txt", "x"));

        Assert.Equal("quota_exceeded", Text(full, "code"));
        Assert.Equal("user", full.StructuredContent!.Value.GetProperty("details").GetProperty("scope").GetString());
        Assert.Equal("node_in_trash", Text(trashed, "code"));
    }

    [Fact]
    public async Task The_content_reaches_neither_the_answers_of_errors_nor_the_logs_nor_the_audit()
    {
        var logs = new DeviceCloud.Integration.Tests.Identity.CapturingLoggerProvider();
        await using var w = await WorldAsync(configure: s => s.AddSingleton<ILoggerProvider>(logs));
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Writer);

        var ok = await ai.CallToolAsync("write_file", Write(w.Folder, "s.txt", Secret));
        var conflict = await ai.CallToolAsync("write_file", Write(w.Folder, "s.txt", Secret));
        var bad = await ai.CallToolAsync("write_file", Write(w.Folder, "t.txt", Secret + "!", encoding: "base64"));

        Assert.True(ok.IsError != true, Raw(ok));
        Assert.Equal(("name_conflict", "invalid_content"), (Text(conflict, "code"), Text(bad, "code")));
        Assert.DoesNotContain(Secret, Raw(conflict) + Raw(bad) + string.Join('\n', logs.Messages) + await w.AllAuditAsync());
    }

    [Fact]
    public async Task A_write_over_the_byte_budget_is_rate_limited_and_stores_nothing()
    {
        await using var w = await WorldAsync(settings: new() { ["Mcp:WriteFile:MaxBytesPerHourPerCredential"] = (10 * 1024 * 1024).ToString() });
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: Writer);
        var content = new string('x', 4 * 1024 * 1024);
        Dictionary<string, object?> Big(char first) => Write(w.Folder, first + ".bin", first + content[1..]);

        var one = await ai.CallToolAsync("write_file", Big('a'));
        var two = await ai.CallToolAsync("write_file", Big('b'));
        var blobs = await w.BlobsAsync();
        var three = await ai.CallToolAsync("write_file", Big('c'));

        Assert.True(one.IsError != true && two.IsError != true, Raw(one) + Raw(two));
        Assert.Equal("rate_limited", Text(three, "code"));
        Assert.Equal(blobs, await w.BlobsAsync());
    }

    private Task<World> WorldAsync(Dictionary<string, string>? settings = null, Action<IServiceCollection>? configure = null) =>
        McpDestructiveToolsTests.WorldAsync(fixture, "2024", settings: settings, configure: configure);

    private static async Task PolicyAsync(World w, object policy)
    {
        var response = await SendAsync(w.Mcp.Host, HttpMethod.Put, $"/api/nodes/{w.Folder}/versioning", policy, w.Bearer);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Task<Guid> AddAsync(World w, Guid parentId, string name, StorageNodeKind kind, Guid? deviceId = null) =>
        AddAsync(w.Mcp, parentId, name, kind, deviceId);

    internal static async Task<Guid> AddAsync(McpHost mcp, Guid parentId, string name, StorageNodeKind kind, Guid? deviceId = null)
    {
        await using var scope = mcp.Host.Factory.Services.CreateAsyncScope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            var parent = (await nodes.LockParentForInsertAsync(new StorageNodeId(parentId), ct))!;
            var ancestors = (await nodes.GetAncestorsAsync(parent.Id, ct)).Skip(1).Select(a => a.Node).ToList();
            var node = StorageNode.CreateChild(StorageNodeId.New(), kind, StorageNodeName.Create(name), parent, ancestors, 128,
                deviceId is null ? null : new DeviceCloud.Storage.Domain.DeviceId(deviceId.Value), DateTimeOffset.UtcNow);
            await nodes.AddAsync(node, ct);
            return node.Id.Value;
        }, CancellationToken.None);
    }

    private static Dictionary<string, object?> Write(Guid parent, string name, string content, string? onConflict = null, string encoding = "utf8")
    {
        var arguments = new Dictionary<string, object?> { ["parentId"] = parent, ["name"] = name, ["content"] = content, ["encoding"] = encoding };
        if (onConflict is not null)
            arguments["onConflict"] = onConflict;
        return arguments;
    }

    private static Dictionary<string, object?> Version(Guid node, Guid version) => new() { ["nodeId"] = node, ["versionId"] = version };

    private static string Sha(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string Raw(CallToolResult result) =>
        result.StructuredContent?.GetRawText() ?? string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static string? Text(CallToolResult result, string property) =>
        result.StructuredContent is { } content && content.TryGetProperty(property, out var value) ? value.GetString() : null;
}
