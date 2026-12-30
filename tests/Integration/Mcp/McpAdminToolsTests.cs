using System.Collections.Concurrent;
using System.Text.Json;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issues 0287 to 0289: <c>set_acl</c>, <c>issue_token</c> and <c>manage_user</c> only leave a request.</summary>
public sealed class McpAdminToolsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private Task<McpDestructiveToolsTests.World> WorldAsync(IdentityRole role = IdentityRole.User,
        Action<IServiceCollection>? configure = null) =>
        McpDestructiveToolsTests.WorldAsync(fixture, "2024", role, configure: configure);

    [Fact]
    public async Task Set_acl_is_never_asked_in_the_conversation_and_runs_when_the_owner_approves()
    {
        await using var w = await WorldAsync();
        var luis = await SeedUserAsync(w.Mcp.Host, "luis", IdentityRole.User);
        var ai = await w.ClientAsync(oob: false, confirm: true);

        var asked = await ai.CallToolAsync("set_acl", Acl(w.Folder, "luis", allow: ["read"]));

        Assert.True(asked.IsError != true, Raw(asked));
        Assert.Equal("approval_required", Text(asked, "status"));
        Assert.Empty(w.Asked);
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        Assert.Equal("authorization.set_ace", (await w.DetailAsync(id)).GetProperty("operation").GetString());
        Assert.DoesNotContain(luis.Value.ToString(), await AclAsync(w, w.Folder));

        await w.ApproveAsync(id);

        Assert.Contains(luis.Value.ToString(), await AclAsync(w, w.Folder));
        Assert.Equal(["User"], await w.AuditPrincipalsAsync("authorization.ace.set"));
        Assert.Contains(id.ToString(), await w.AuditDetailsAsync("authorization.ace.set"));

        var removal = await ai.CallToolAsync("set_acl", Acl(w.Folder, "luis", remove: true));
        var removalId = removal.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        Assert.Equal("authorization.remove_ace", (await w.DetailAsync(removalId)).GetProperty("operation").GetString());
        await w.ApproveAsync(removalId);
        Assert.DoesNotContain(luis.Value.ToString(), await AclAsync(w, w.Folder));
    }

    [Fact]
    public async Task Set_acl_does_not_tell_whether_the_principal_exists()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: true, confirm: true);

        var asked = await ai.CallToolAsync("set_acl", Acl(w.Folder, "nadie", allow: ["read"]));
        Assert.Equal("approval_required", Text(asked, "status"));
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        await w.ApproveAsync(id);
        var read = await ai.CallToolAsync("get_approval", Approval(id));

        Assert.Equal("principal_not_found", (await w.DetailAsync(id)).GetProperty("failureCode").GetString());
        Assert.Equal("failed", Text(read, "status"));
        Assert.Equal("execution_failed", Text(read, "failureCode"));
        Assert.DoesNotContain("principal", Raw(read), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Set_acl_refuses_a_folder_out_of_scope_and_a_removal_with_actions()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: true, confirm: true, scope: w.Other);

        var outside = await ai.CallToolAsync("set_acl", Acl(w.Folder, "root", allow: ["read"]));
        var both = await ai.CallToolAsync("set_acl", Acl(w.Other, "root", allow: ["read"], remove: true));
        var denyToo = await ai.CallToolAsync("set_acl", Acl(w.Other, "root", deny: ["read"], remove: true));

        Assert.Equal("node_not_found", Text(outside, "code"));
        Assert.Equal("invalid_arguments", Text(both, "code"));
        Assert.Equal("invalid_arguments", Text(denyToo, "code"));
        Assert.Equal(0, await w.RequestsAsync());
    }

    [Fact]
    public async Task The_secret_of_an_issued_token_reaches_only_the_approver()
    {
        var logs = new Logs();
        await using var w = await WorldAsync(configure: services => services.AddSingleton<ILoggerProvider>(logs));
        var ai = await w.ClientAsync(oob: true, confirm: true);

        var asked = await ai.CallToolAsync("issue_token", Token(w.Folder, ["read"], days: 10));

        Assert.True(asked.IsError != true, Raw(asked));
        Assert.Equal("approval_required", Text(asked, "status"));
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        var approved = await w.ApproveAsync(id);
        var secret = approved.GetProperty("shownOnce").GetProperty("secret").GetString()!;
        var read = await ai.CallToolAsync("get_approval", Approval(id));

        var result = read.StructuredContent!.Value.GetProperty("result");
        Assert.Equal(["expiresAt", "kind", "prefix", "tokenId"], result.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("ai", result.GetProperty("kind").GetString());
        Assert.DoesNotContain(secret, Raw(read));
        Assert.DoesNotContain(secret, await w.EverythingStoredAsync());
        Assert.DoesNotContain(logs.Messages, m => m.Contains(secret, StringComparison.Ordinal));
        Assert.NotEmpty(logs.Messages);
    }

    [Fact]
    public async Task Issue_token_takes_an_api_key_with_its_warning_and_the_rules_of_the_operation()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: ["read"], scope: w.Folder);

        var later = await ai.CallToolAsync("issue_token", Token(w.Folder, ["read"], days: 60));
        var more = await ai.CallToolAsync("issue_token", Token(w.Folder, ["read", "write"], days: 10));
        var sensitive = await ai.CallToolAsync("issue_token", Token(w.Folder, ["read", "token.issue"], days: 10));
        var outside = await ai.CallToolAsync("issue_token", Token(w.Other, ["read"], days: 10));
        Assert.Equal("expiration_exceeds_requester", Text(later, "code"));
        Assert.Equal("scope_exceeds_requester", Text(more, "code"));
        Assert.Equal("forbidden_scope_action", Text(sensitive, "code"));
        Assert.Equal("node_not_found", Text(outside, "code"));
        Assert.Equal(0, await w.RequestsAsync());

        var key = await ai.CallToolAsync("issue_token", Token(w.Folder, ["read"], days: 10, kind: "api_key"));

        Assert.Equal("approval_required", Text(key, "status"));
        var detail = await w.DetailAsync(key.StructuredContent!.Value.GetProperty("approvalId").GetGuid());
        Assert.Contains("API REST", detail.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task Manage_user_creates_an_account_and_keeps_the_link_out_of_what_the_AI_reads()
    {
        await using var w = await WorldAsync(IdentityRole.Admin);
        var ai = await w.ClientAsync(oob: true, confirm: true);

        var asked = await ai.CallToolAsync("manage_user", User("create", "nuevo", "Nuevo"));

        Assert.True(asked.IsError != true, Raw(asked));
        Assert.Equal("approval_required", Text(asked, "status"));
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        var approved = await w.ApproveAsync(id);
        var link = approved.GetProperty("shownOnce").GetProperty("url").GetString()!;
        var secret = link[(link.LastIndexOfAny(['=', '/', '#']) + 1)..];
        var read = await ai.CallToolAsync("get_approval", Approval(id));

        Assert.Equal("succeeded", Text(read, "status"));
        Assert.Equal("nuevo", read.StructuredContent!.Value.GetProperty("result").GetProperty("userName").GetString());
        Assert.DoesNotContain(secret, Raw(read));
        Assert.DoesNotContain(secret, await w.EverythingStoredAsync());
    }

    [Fact]
    public async Task Manage_user_does_not_tell_whether_the_user_exists_and_refuses_what_it_does_not_offer()
    {
        await using var w = await WorldAsync(IdentityRole.Admin);
        var ai = await w.ClientAsync(oob: true, confirm: true);

        var role = await ai.CallToolAsync("manage_user", User("change_role", "nadie"));
        var named = await ai.CallToolAsync("manage_user", User("unlock", "nadie", "Nadie"));
        Assert.Equal("invalid_arguments", Text(role, "code"));
        Assert.Equal("invalid_request", Text(named, "code"));
        Assert.Equal(0, await w.RequestsAsync());

        var asked = await ai.CallToolAsync("manage_user", User("unlock", "nadie"));
        Assert.Equal("approval_required", Text(asked, "status"));
        var id = asked.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
        await w.ApproveAsync(id);
        var read = await ai.CallToolAsync("get_approval", Approval(id));

        Assert.Equal("user_not_found", (await w.DetailAsync(id)).GetProperty("failureCode").GetString());
        Assert.Equal("execution_failed", Text(read, "failureCode"));
    }

    [Fact]
    public async Task A_user_cannot_ask_to_manage_users()
    {
        await using var w = await WorldAsync();
        var ai = await w.ClientAsync(oob: true, confirm: true);

        var asked = await ai.CallToolAsync("manage_user", User("unlock", "root"));

        Assert.Equal("user_management_not_allowed", Text(asked, "code"));
        Assert.Equal(0, await w.RequestsAsync());
    }

    private static async Task<string> AclAsync(McpDestructiveToolsTests.World w, Guid node)
    {
        var response = await SendAsync(w.Mcp.Host, HttpMethod.Get, $"/api/nodes/{node}/acl", null, w.Bearer);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return body;
    }

    private static Dictionary<string, object?> Acl(Guid node, string userName, string[]? allow = null, string[]? deny = null,
        bool? remove = null)
    {
        var arguments = new Dictionary<string, object?> { ["nodeId"] = node, ["principal"] = new { type = "user", name = userName } };
        if (allow is not null) arguments["allow"] = allow;
        if (deny is not null) arguments["deny"] = deny;
        if (remove is not null) arguments["remove"] = remove;
        return arguments;
    }

    private static Dictionary<string, object?> Token(Guid node, string[] actions, int days, string? kind = null)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["name"] = "galeria", ["scopeNodeIds"] = new[] { node }, ["scopeActions"] = actions,
            ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(days),
        };
        if (kind is not null) arguments["kind"] = kind;
        return arguments;
    }

    private static Dictionary<string, object?> User(string operation, string userName, string? displayName = null)
    {
        var arguments = new Dictionary<string, object?> { ["operation"] = operation, ["userName"] = userName };
        if (displayName is not null) arguments["displayName"] = displayName;
        return arguments;
    }

    private static Dictionary<string, object?> Approval(Guid id) => new() { ["approvalId"] = id };

    private static string Raw(CallToolResult result) =>
        result.StructuredContent?.GetRawText() ?? string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static string? Text(CallToolResult result, string property) =>
        result.StructuredContent is { } content && content.TryGetProperty(property, out var value) ? value.GetString() : null;

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
