using System.Net;
using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>Issue 0287 (server part): the ACE operations asked by the AI and decided over the approvals API, with the real Host and PostgreSQL.</summary>
public sealed class AceApprovalEndToEndTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task Approving_sets_and_then_removes_the_ACE_as_the_approver_with_the_password_again()
    {
        await using var w = await WorldAsync();

        var set = await RequestAsync(w, "authorization.set_ace",
            new { nodeId = w.Folder, principal = new { type = "user", name = "Pablo" }, allow = new[] { "read" } });
        var detail = await DetailAsync(w, set.Id);
        var response = await ApproveAsync(w, set.Id, detail);

        Assert.True(detail.GetProperty("view").GetProperty("principal").GetProperty("exists").GetBoolean(), detail.GetRawText());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var done = await DetailAsync(w, set.Id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        await AssertAuditAsync(w, "authorization.ace.set", set.Id);

        var remove = await RequestAsync(w, "authorization.remove_ace",
            new { nodeId = w.Folder, principal = new { type = "user", name = "pablo" }, remove = true });
        var second = await ApproveAsync(w, remove.Id, await DetailAsync(w, remove.Id));

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var removed = await DetailAsync(w, remove.Id);
        Assert.True(removed.GetProperty("status").GetString() == "succeeded", removed.GetRawText());
        await AssertAuditAsync(w, "authorization.ace.removed", remove.Id);
    }

    [Fact]
    public async Task A_stranger_is_asked_for_like_anyone_else_and_fails_only_when_approved()
    {
        await using var w = await WorldAsync();

        var request = await RequestAsync(w, "authorization.set_ace",
            new { nodeId = w.Folder, principal = new { type = "user", name = "nadie" }, allow = new[] { "read" } });
        var detail = await DetailAsync(w, request.Id);
        await ApproveAsync(w, request.Id, detail);

        Assert.False(detail.GetProperty("view").GetProperty("principal").GetProperty("exists").GetBoolean(), detail.GetRawText());
        var done = await DetailAsync(w, request.Id);
        Assert.Equal("failed", done.GetProperty("status").GetString());
        Assert.Contains("principal_not_found", done.GetRawText());
    }

    [Fact]
    public async Task A_code_that_tells_about_the_principal_is_only_for_the_approver()
    {
        await using var w = await WorldAsync();

        var request = await RequestAsync(w, "authorization.set_ace",
            new { nodeId = w.Folder, principal = new { type = "user", name = "lucia" }, allow = new[] { "read" } });
        await ApproveAsync(w, request.Id, await DetailAsync(w, request.Id));

        Assert.Contains("ace_affects_self", (await DetailAsync(w, request.Id)).GetRawText());
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var stored = Assert.Single(await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Database
            .SqlQuery<string>($"SELECT r::text AS \"Value\" FROM approvals.approval_requests r WHERE \"Id\" = {request.Id}").ToListAsync());
        Assert.Contains("execution_failed", stored);
    }

    private static async Task AssertAuditAsync(World w, string action, Guid approval)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var entry = Assert.Single(await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == action && e.TargetId == w.Pablo).ToListAsync());
        Assert.Equal(("user", (Guid?)w.User), (entry.PrincipalType.ToLowerInvariant(), entry.PrincipalId));
        Assert.Contains(approval.ToString(), JsonSerializer.Serialize(entry.DetailsJson));
    }

    private sealed record World(OidcTestHost Host, string Bearer, Guid Folder, Guid Root, Guid User, Guid Pablo) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<World> WorldAsync()
    {
        var database = $"mcpace_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, await LoginAsync(host, "root"));
        var root = (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid();
        var bearer = await LoginAsync(host, "lucia");
        var folder = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{root}/folders", new { name = "Fotos" }, bearer);
        Assert.Equal(HttpStatusCode.Created, folder.StatusCode);
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        return new World(host, bearer, (await JsonAsync(folder)).GetProperty("id").GetGuid(),
            root, lucia.Value, pablo.Value);
    }

    private static async Task GrantReadAsync(World w, Guid node, Guid user)
    {
        var response = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{user}",
            new { allow = new[] { "read" }, deny = Array.Empty<string>() }, w.Bearer);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<ApprovalSummary> RequestAsync(World w, string operation, object parameters)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ai = await AiAsync(w, ["read", "write"]);
        var result = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>().RequestAsync(ai, operation,
            JsonSerializer.SerializeToElement(parameters), null, CancellationToken.None);
        Assert.True(result is RequestApprovalResult.Created, result.ToString());
        return ((RequestApprovalResult.Created)result).Approval;
    }

    /// <summary>The executor loads the principal of the requester again: the token has to exist.</summary>
    private static async Task<CurrentPrincipal> AiAsync(World w, string[] actions)
    {
        var issued = await SendAsync(w.Host, HttpMethod.Post, "/api/tokens",
            new { name = "asistente", kind = "ai", scopeNodeIds = new[] { w.Root }, scopeActions = actions, expiresAt = DateTimeOffset.UtcNow.AddDays(30) }, w.Bearer);
        Assert.True(issued.IsSuccessStatusCode, await issued.Content.ReadAsStringAsync());
        var token = (await JsonAsync(issued)).GetProperty("id").GetGuid();
        return new CurrentPrincipal(PrincipalType.Token, token, w.User, GlobalRole.User,
            new TokenScope([w.Root], actions), null, null) { TokenKind = TokenCredentialKind.Ai };
    }

    private static async Task<JsonElement> DetailAsync(World w, Guid id) =>
        await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/approvals/{id}", null, w.Bearer));

    private static async Task<HttpResponseMessage> ApproveAsync(World w, Guid id, JsonElement detail)
    {
        var proof = await SendAsync(w.Host, HttpMethod.Post, "/api/auth/reauthenticate",
            new { password = Password, purpose = "approval", targetId = id.ToString() }, w.Bearer);
        Assert.True(proof.IsSuccessStatusCode, await proof.Content.ReadAsStringAsync());
        var reauthProof = (await JsonAsync(proof)).GetProperty("reauthProof").GetString();
        var message = new HttpRequestMessage(HttpMethod.Post, $"/api/approvals/{id}/approve")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                paramsHash = detail.GetProperty("paramsHash").GetString(),
                viewHash = detail.GetProperty("viewHash").GetString(),
                reauthProof,
            }),
        };
        message.Headers.Authorization = new("Bearer", w.Bearer);
        message.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        return await w.Host.SecureClient().SendAsync(message);
    }
}
