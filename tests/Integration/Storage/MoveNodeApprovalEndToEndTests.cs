using System.Net;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0302 (server part): <c>storage.move_node</c> asked by the AI and decided over the approvals API, with the real Host and PostgreSQL.</summary>
public sealed class MoveNodeApprovalEndToEndTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task Approving_moves_the_folder_as_the_approver_and_the_AI_never_learns_who_will_see_it()
    {
        await using var w = await WorldAsync();
        await GrantReadAsync(w, w.Shared, w.Pablo);

        var request = await RequestMoveAsync(w);
        var detail = await DetailAsync(w, request.Id);
        var response = await ApproveAsync(w, request.Id, detail);

        Assert.DoesNotContain("pablo", request.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("al pedirlo, lo iba a ver 1 persona más", request.Summary);
        Assert.Equal("pablo", detail.GetProperty("view").GetProperty("newReaders")[0].GetProperty("userName").GetString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var done = await DetailAsync(w, request.Id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        Assert.DoesNotContain("pablo", done.GetProperty("result").GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(w.Shared, await ParentAsync(w));
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var entry = Assert.Single(await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "storage.node.moved").ToListAsync());
        Assert.Equal(("user", (Guid?)w.User), (entry.PrincipalType.ToLowerInvariant(), entry.PrincipalId));
        Assert.Contains(request.Id.ToString(), System.Text.Json.JsonSerializer.Serialize(entry.DetailsJson));
    }

    [Fact]
    public async Task A_new_reader_between_the_view_and_the_approval_shows_it_again_and_moves_nothing()
    {
        await using var w = await WorldAsync();
        await GrantReadAsync(w, w.Shared, w.Pablo);
        var request = await RequestMoveAsync(w);
        var detail = await DetailAsync(w, request.Id);
        await GrantReadAsync(w, w.Shared, (await SeedUserAsync(w.Host, "marta", IdentityRole.User)).Value);

        var response = await ApproveAsync(w, request.Id, detail);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("approval_stale", await response.Content.ReadAsStringAsync());
        Assert.Equal(w.Root, await ParentAsync(w));
    }

    [Fact]
    public async Task A_file_added_to_the_folder_asks_to_look_again_and_then_it_is_moved()
    {
        await using var w = await WorldAsync();
        var request = await RequestMoveAsync(w);
        var seen = await DetailAsync(w, request.Id);
        await AddFileAsync(w);

        var stale = await ApproveAsync(w, request.Id, seen);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("approval_stale", await stale.Content.ReadAsStringAsync());
        var again = await DetailAsync(w, request.Id);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(w, request.Id, again)).StatusCode);
        var done = await DetailAsync(w, request.Id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        Assert.Equal(w.Shared, await ParentAsync(w));
    }

    private static async Task AddFileAsync(World w)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ai = await AiAsync(w, ["read", "write"]);
        await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Nodes.WriteInlineFile>().WriteAsync(ai,
            new DeviceCloud.Storage.Application.Nodes.InlineWriteRequest(w.Folder, "nuevo.txt", DeviceCloud.Storage.Contracts.NamePolicy.FailIfExists),
            "hola"u8.ToArray(), confirm: false, null, CancellationToken.None);
    }

    private sealed record World(OidcTestHost Host, string Bearer, Guid Folder, Guid Shared, Guid Root, Guid User, Guid Pablo) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<World> WorldAsync()
    {
        var database = $"mcpmove_{Guid.NewGuid():N}";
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
        var shared = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{root}/folders", new { name = "Compartido" }, bearer);
        Assert.Equal(HttpStatusCode.Created, shared.StatusCode);
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        return new World(host, bearer, (await JsonAsync(folder)).GetProperty("id").GetGuid(),
            (await JsonAsync(shared)).GetProperty("id").GetGuid(), root, lucia.Value, pablo.Value);
    }

    private static async Task GrantReadAsync(World w, Guid node, Guid user)
    {
        var response = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{user}",
            new { allow = new[] { "read" }, deny = Array.Empty<string>() }, w.Bearer);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<ApprovalSummary> RequestMoveAsync(World w)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ai = await AiAsync(w, ["read", "write", "move"]);
        var result = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>().RequestAsync(ai, "storage.move_node",
            System.Text.Json.JsonSerializer.SerializeToElement(new { nodeId = w.Folder, newParentId = w.Shared }), null, CancellationToken.None);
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

    private static async Task<System.Text.Json.JsonElement> DetailAsync(World w, Guid id) =>
        await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/approvals/{id}", null, w.Bearer));

    private static async Task<HttpResponseMessage> ApproveAsync(World w, Guid id, System.Text.Json.JsonElement detail)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, $"/api/approvals/{id}/approve")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                paramsHash = detail.GetProperty("paramsHash").GetString(),
                viewHash = detail.GetProperty("viewHash").GetString(),
            }),
        };
        message.Headers.Authorization = new("Bearer", w.Bearer);
        message.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        return await w.Host.SecureClient().SendAsync(message);
    }

    private static async Task<Guid> ParentAsync(World w) =>
        (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{w.Folder}", null, w.Bearer))).GetProperty("parentId").GetGuid();
}
