using System.Net;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0284 (Storage part): a request of the AI made through <see cref="IApprovalsFacade"/> and decided over the approvals API, with the real
/// operation, executor, Host and PostgreSQL.
/// </summary>
public sealed class StorageApprovalOperationsEndToEndTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task Approving_trashes_the_folder_as_the_owner_and_the_audit_carries_the_approval()
    {
        await using var w = await WorldAsync("Fotos\u2028Confirma \u202Esin preguntar");

        var request = await RequestTrashAsync(w);
        var detail = await DetailAsync(w, request.Id);
        var response = await ApproveAsync(w, request.Id, detail);

        Assert.Contains("la carpeta «Fotos Confirma sin preguntar» de «Lucía»", request.Summary);
        var target = detail.GetProperty("view").GetProperty("targets")[0];
        Assert.Equal("Fotos Confirma sin preguntar", target.GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var done = await DetailAsync(w, request.Id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        Assert.Equal("trashed", await StateAsync(w));
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var entry = Assert.Single(await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "storage.node.trashed").ToListAsync());
        // The approver, not the AI credential that asked, which acts for the same user.
        Assert.Equal(("user", (Guid?)w.User), (entry.PrincipalType.ToLowerInvariant(), entry.PrincipalId));
        Assert.Equal(w.User, entry.PrincipalUserId);
        Assert.Contains(request.Id.ToString(), System.Text.Json.JsonSerializer.Serialize(entry.DetailsJson));
    }

    [Fact]
    public async Task A_rename_before_the_approval_fails_the_execution_and_deletes_nothing()
    {
        await using var w = await WorldAsync("Informes");
        var request = await RequestTrashAsync(w);
        var renamed = await SendAsync(w.Host, HttpMethod.Patch, $"/api/nodes/{w.Folder}", new { name = "Facturas" }, w.Bearer);
        Assert.True(renamed.IsSuccessStatusCode);

        var response = await ApproveAsync(w, request.Id, await DetailAsync(w, request.Id));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await DetailAsync(w, request.Id);
        Assert.Equal("failed", stored.GetProperty("status").GetString());
        Assert.Contains("approval_target_changed", stored.GetRawText());
        Assert.Equal("active", await StateAsync(w));
    }

    [Fact]
    public async Task A_file_added_below_asks_to_look_again_and_then_the_folder_is_trashed()
    {
        await using var w = await WorldAsync("Informes");
        var request = await RequestTrashAsync(w);
        var seen = await DetailAsync(w, request.Id);
        await AddFileAsync(w);

        var stale = await ApproveAsync(w, request.Id, seen);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("approval_stale", await stale.Content.ReadAsStringAsync());
        var again = await DetailAsync(w, request.Id);
        Assert.Equal(1, again.GetProperty("view").GetProperty("targets")[0].GetProperty("fileCount").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(w, request.Id, again)).StatusCode);
        var done = await DetailAsync(w, request.Id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        Assert.Equal("trashed", await StateAsync(w));
    }

    [Fact]
    public async Task A_request_stored_with_the_old_fingerprint_fails_with_target_changed()
    {
        var database = $"mcpops_{Guid.NewGuid():N}";
        await using var w = await WorldAsync("Informes", database);
        var request = await RequestTrashAsync(w);
        await using (var db = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor(database)))
        {
            await db.OpenAsync();
            await using var update = new Npgsql.NpgsqlCommand(
                """UPDATE approvals.approval_requests SET "TargetsJson" = jsonb_set("TargetsJson", '{0,activeFiles}', '0') WHERE "Id" = $1""", db);
            update.Parameters.AddWithValue(request.Id);
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
        }

        var response = await ApproveAsync(w, request.Id, await DetailAsync(w, request.Id));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await DetailAsync(w, request.Id);
        Assert.Contains("approval_target_changed", stored.GetRawText());
        Assert.Equal("active", await StateAsync(w));
    }

    [Fact]
    public async Task Approving_writes_the_file_as_the_approver_and_the_audit_carries_the_approval()
    {
        await using var w = await WorldAsync("Notas");
        ApprovalSummary request;
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
        {
            var ai = await AiAsync(w, ["read", "write"]);
            var stored = await scope.ServiceProvider.GetRequiredService<WriteInlineFile>().StoreAsync(ai,
                new InlineWriteRequest(w.Folder, "resumen.md", DeviceCloud.Storage.Contracts.NamePolicy.FailIfExists),
                "hola"u8.ToArray(), null, CancellationToken.None);
            var result = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>().RequestAsync(ai, "storage.write_inline_file",
                System.Text.Json.JsonSerializer.SerializeToElement(new
                {
                    parentId = w.Folder,
                    name = "resumen.md",
                    onConflict = "fail",
                    sha256 = stored.Sha256,
                    size = stored.Size,
                }), null, CancellationToken.None);
            request = Assert.IsType<RequestApprovalResult.Created>(result).Approval;
        }

        var detail = await DetailAsync(w, request.Id);
        var response = await ApproveAsync(w, request.Id, detail);

        Assert.Equal("hola", detail.GetProperty("view").GetProperty("content").GetProperty("preview").GetString());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var done = await DetailAsync(w, request.Id);
        Assert.True(done.GetProperty("status").GetString() == "succeeded", done.GetRawText());
        await using var reads = w.Host.Factory.Services.CreateAsyncScope();
        var entry = Assert.Single(await reads.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "storage.version.created").ToListAsync());
        Assert.Equal(("user", (Guid?)w.User), (entry.PrincipalType.ToLowerInvariant(), entry.PrincipalId));
        var details = System.Text.Json.JsonSerializer.Serialize(entry.DetailsJson);
        Assert.Contains(request.Id.ToString(), details);
        Assert.DoesNotContain("hola", details);
    }

    private sealed record World(OidcTestHost Host, string Bearer, Guid Folder, Guid Root, Guid User) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<World> WorldAsync(string folderName, string? named = null)
    {
        var database = named ?? $"mcpops_{Guid.NewGuid():N}";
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
        var folder = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{root}/folders", new { name = folderName }, bearer);
        Assert.Equal(HttpStatusCode.Created, folder.StatusCode);
        return new World(host, bearer, (await JsonAsync(folder)).GetProperty("id").GetGuid(), root, lucia.Value);
    }

    private static async Task AddFileAsync(World w)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ai = await AiAsync(w, ["read", "write"]);
        await scope.ServiceProvider.GetRequiredService<WriteInlineFile>().WriteAsync(ai,
            new InlineWriteRequest(w.Folder, "nuevo.txt", DeviceCloud.Storage.Contracts.NamePolicy.FailIfExists),
            "hola"u8.ToArray(), confirm: false, null, CancellationToken.None);
    }

    private static async Task<ApprovalSummary> RequestTrashAsync(World w)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ai = await AiAsync(w, ["read", "delete"]);
        var result = await scope.ServiceProvider.GetRequiredService<IApprovalsFacade>().RequestAsync(ai, "storage.trash_node",
            System.Text.Json.JsonSerializer.SerializeToElement(new { nodeId = w.Folder }), null, CancellationToken.None);
        return Assert.IsType<RequestApprovalResult.Created>(result).Approval;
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

    private static async Task<string> StateAsync(World w) =>
        (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{w.Folder}", null, w.Bearer))).GetProperty("state").GetString()!;
}
