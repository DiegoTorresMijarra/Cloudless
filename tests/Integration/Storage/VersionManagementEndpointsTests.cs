using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityTokenScope = DeviceCloud.Identity.Domain.TokenScope;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using IdentityUserId = DeviceCloud.Identity.Domain.UserId;
using StorageNodeId = DeviceCloud.Storage.Domain.NodeId;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0058: restoring and deleting Versions with the real Host, PostgreSQL and the file system Blob store (ADR-0017, integration layer):
/// the counters, the references to the Blob, the audit and the absence of 5xx under concurrency.
/// </summary>
public sealed class VersionManagementEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly DateTimeOffset T08 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"versions_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private sealed record Lucia(string Bearer, Guid Root, Guid Space, Guid User);

    private static async Task<Lucia> LuciaAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        return new Lucia(await LoginAsync(host, "lucia"), body.GetProperty("rootNodeId").GetGuid(), body.GetProperty("id").GetGuid(), lucia.Value);
    }

    private static CurrentPrincipal AsUser(Guid user) =>
        new(DeviceCloud.Identity.Contracts.PrincipalType.User, user, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static async Task<CommitVersionResult> TryCommitAsync(OidcTestHost host, Lucia lucia, string name, byte[] content, DateTimeOffset mtime)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        Assert.True(await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, default) is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent);
        return await ingestion.CommitVersionAsync(AsUser(lucia.User), new CommitVersionRequest(lucia.Root, name, hash, content.Length, mtime, null), default);
    }

    private static async Task<Guid> CommitAsync(OidcTestHost host, Lucia lucia, string name, byte[] content, DateTimeOffset mtime) =>
        Assert.IsType<CommitVersionResult.Created>(await TryCommitAsync(host, lucia, name, content, mtime)).NodeId;

    private sealed record Row(Guid Id, long Size, bool IsCurrent, Guid? RestoredFrom);

    private static async Task<List<Row>> VersionsAsync(OidcTestHost host, Lucia lucia, Guid node)
    {
        var response = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{node}/versions", null, lucia.Bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).EnumerateArray().Select(v => new Row(v.GetProperty("id").GetGuid(), v.GetProperty("size").GetInt64(),
            v.GetProperty("isCurrent").GetBoolean(), v.GetProperty("restoredFromVersionId").ValueKind == JsonValueKind.Null ? null : v.GetProperty("restoredFromVersionId").GetGuid())).ToList();
    }

    private static async Task<long> UsedAsync(OidcTestHost host, Lucia lucia)
    {
        var space = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{lucia.Space}", null, lucia.Bearer));
        return space.GetProperty("usedBytes").GetInt64();
    }

    private static async Task<long> UserUsedAsync(OidcTestHost host, Lucia lucia)
    {
        var me = await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/me/storage", null, lucia.Bearer));
        return me.GetProperty("usedBytes").GetInt64();
    }

    private static async Task<long> RefCountAsync(OidcTestHost host, byte[] content)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<IBlobIndex>().GetAsync(new DeviceCloud.Storage.Domain.BlobHash(Convert.ToHexStringLower(SHA256.HashData(content))), default);
        return row?.RefCount ?? -1;
    }

    private static async Task<List<(string Action, JsonElement Data)>> AuditAsync(OidcTestHost host, string action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.Clone())).ToList();
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static Task<HttpResponseMessage> RestoreAsync(OidcTestHost host, string bearer, Guid node, Guid version) =>
        SendAsync(host, HttpMethod.Post, $"/api/nodes/{node}/versions/{version}/restore", null, bearer);

    private static Task<HttpResponseMessage> DeleteAsync(OidcTestHost host, string bearer, Guid node, Guid version, object? body) =>
        SendAsync(host, HttpMethod.Delete, $"/api/nodes/{node}/versions/{version}", body, bearer);

    private static async Task<string> TokenAsync(OidcTestHost host, Lucia lucia, params string[] actions)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), new IdentityUserId(lucia.User), TokenKind.ApiKey, "alcance", generated.Prefix, generated.Hash,
                IdentityTokenScope.Create([lucia.Root], actions), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    private static async Task TrashAsync(OidcTestHost host, Lucia lucia, Guid node)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(token =>
            scope.ServiceProvider.GetRequiredService<INodeRepository>().TrashSubtreeAsync(new StorageNodeId(node),
                new DeviceCloud.Storage.Domain.PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, lucia.User, new DeviceCloud.Storage.Domain.UserId(lucia.User)), DateTimeOffset.UtcNow, token), default);
    }

    /// <summary>"doc.txt" with V1 (1000 bytes) and V2 (400 bytes, current).</summary>
    private async Task<(OidcTestHost Host, Lucia Lucia, Guid Node, byte[] V1, byte[] V2, Guid V1Id, Guid V2Id)> TwoVersionsAsync()
    {
        var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var (v1, v2) = (Bytes(1000, 1), Bytes(400, 2));
        var node = await CommitAsync(host, lucia, "doc.txt", v1, T08);
        await CommitAsync(host, lucia, "doc.txt", v2, T08.AddHours(1));
        var rows = await VersionsAsync(host, lucia, node);
        return (host, lucia, node, v1, v2, rows.Single(r => !r.IsCurrent).Id, rows.Single(r => r.IsCurrent).Id);
    }

    // Escenario: restaurar una Versión anterior
    [Fact]
    public async Task Restoring_V1_answers_201_creates_V3_current_with_the_content_of_V1_and_counts_for_the_quota_and_the_audit()
    {
        var (host, lucia, node, v1, v2, v1Id, v2Id) = await TwoVersionsAsync();
        await using var _ = host;

        var response = await RestoreAsync(host, lucia.Bearer, node, v1Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var v3 = (await JsonAsync(response)).GetProperty("versionId").GetGuid();
        var rows = await VersionsAsync(host, lucia, node);
        Assert.Equal(3, rows.Count);
        Assert.Equal((v3, 1000L, v1Id), (rows.Single(r => r.IsCurrent).Id, rows.Single(r => r.IsCurrent).Size, rows.Single(r => r.IsCurrent).RestoredFrom));
        Assert.Contains(rows, r => r.Id == v1Id && !r.IsCurrent);
        Assert.Contains(rows, r => r.Id == v2Id && !r.IsCurrent);
        Assert.Equal(2400L, await UsedAsync(host, lucia)); // 1000 + 400 + 1000
        Assert.Equal(2400L, await UserUsedAsync(host, lucia));
        Assert.Equal((2L, 1L), (await RefCountAsync(host, v1), await RefCountAsync(host, v2)));
        var download = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{node}/content", null, lucia.Bearer);
        Assert.Equal(v1, await download.Content.ReadAsByteArrayAsync());
        var audit = Assert.Single(await AuditAsync(host, "storage.version.restored"));
        Assert.Equal(v1Id.ToString(), audit.Data.GetProperty("data").GetProperty("restoredFromVersionId").GetString());
    }

    // Escenario: restaurar la que ya es actual
    [Fact]
    public async Task Restoring_the_current_Version_is_409_version_already_current_and_changes_nothing()
    {
        var (host, lucia, node, _, _, _, v2Id) = await TwoVersionsAsync();
        await using var _ = host;

        var response = await RestoreAsync(host, lucia.Bearer, node, v2Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("version_already_current", await CodeAsync(response));
        Assert.Equal(2, (await VersionsAsync(host, lucia, node)).Count);
        Assert.Equal(1400L, await UsedAsync(host, lucia));
    }

    // Escenario: restaurar sin cuota
    [Fact]
    public async Task Restoring_without_space_quota_is_507_quota_exceeded_space_and_nothing_changes()
    {
        var (host, lucia, node, v1, _, v1Id, _) = await TwoVersionsAsync();
        await using var _ = host;
        var set = await SendAsync(host, HttpMethod.Put, $"/api/spaces/{lucia.Space}/quota", new { quotaBytes = 1800L }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);

        var response = await RestoreAsync(host, lucia.Bearer, node, v1Id);

        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(("quota_exceeded", "space"), (body.GetProperty("code").GetString(), body.GetProperty("scope").GetString()));
        Assert.Equal((1000L, 400L), Shortfall(body));
        Assert.Equal(2, (await VersionsAsync(host, lucia, node)).Count);
        Assert.Equal((1400L, 1400L), (await UsedAsync(host, lucia), await UserUsedAsync(host, lucia)));
        Assert.Equal(1L, await RefCountAsync(host, v1));
        Assert.Single(await AuditAsync(host, "storage.quota.exceeded"));
        Assert.Empty(await AuditAsync(host, "storage.version.restored"));
    }

    // Escenario: restaurar sin cuota del usuario; lo reservado por una Ejecución no está disponible (0160)
    [Fact]
    public async Task Restoring_without_user_quota_is_507_quota_exceeded_user_with_the_bytes_and_reserved_ones_are_not_available()
    {
        var (host, lucia, node, _, _, v1Id, _) = await TwoVersionsAsync();
        await using var _ = host;
        var set = await SendAsync(host, HttpMethod.Put, $"/api/admin/users/{lucia.User}/quota", new { quotaBytes = 1900L }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var reserved = await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().ReserveQuotaAsync(
                new QuotaReservationRequest("BackupRun", Guid.NewGuid(), lucia.Space, lucia.User, 200, DateTimeOffset.UtcNow.AddDays(1)), default);
            Assert.IsType<QuotaReservationResult.Reserved>(reserved);
        }

        var response = await RestoreAsync(host, lucia.Bearer, node, v1Id);

        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(("quota_exceeded", "user"), (body.GetProperty("code").GetString(), body.GetProperty("scope").GetString()));
        Assert.Equal((1000L, 300L), Shortfall(body)); // 1900 - 1400 used - 200 reserved
        Assert.Equal(2, (await VersionsAsync(host, lucia, node)).Count);
        Assert.Equal((1400L, 1400L), (await UsedAsync(host, lucia), await UserUsedAsync(host, lucia)));
    }

    private static (long?, long?) Shortfall(System.Text.Json.JsonElement body) =>
        (body.TryGetProperty("requiredBytes", out var required) ? required.GetInt64() : null,
         body.TryGetProperty("availableBytes", out var available) ? available.GetInt64() : null);

    // Escenario: borrar una Versión anterior
    [Fact]
    public async Task Deleting_V1_answers_204_removes_it_releases_the_counters_and_the_blob_and_is_audited()
    {
        var (host, lucia, node, v1, v2, v1Id, _) = await TwoVersionsAsync();
        await using var _ = host;

        var response = await DeleteAsync(host, lucia.Bearer, node, v1Id, new { confirm = true });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var rows = await VersionsAsync(host, lucia, node);
        Assert.Equal(400L, Assert.Single(rows).Size);
        Assert.Equal((400L, 400L), (await UsedAsync(host, lucia), await UserUsedAsync(host, lucia)));
        Assert.Equal((0L, 1L), (await RefCountAsync(host, v1), await RefCountAsync(host, v2)));
        var audit = Assert.Single(await AuditAsync(host, "storage.version.deleted"));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(v1)), audit.Data.GetProperty("data").GetProperty("blobHash").GetString());
    }

    // Escenario: sin confirmación
    [Fact]
    public async Task Deleting_without_confirmation_or_without_body_is_409_confirmation_required_and_keeps_the_Version()
    {
        var (host, lucia, node, _, _, v1Id, _) = await TwoVersionsAsync();
        await using var _ = host;

        var denied = await DeleteAsync(host, lucia.Bearer, node, v1Id, new { confirm = false });
        var empty = await DeleteAsync(host, lucia.Bearer, node, v1Id, null);

        Assert.Equal((HttpStatusCode.Conflict, "confirmation_required"), (denied.StatusCode, await CodeAsync(denied)));
        Assert.Equal((HttpStatusCode.Conflict, "confirmation_required"), (empty.StatusCode, await CodeAsync(empty)));
        Assert.Equal(2, (await VersionsAsync(host, lucia, node)).Count);
        Assert.Equal(1400L, await UsedAsync(host, lucia));
    }

    // Escenario: borrar la Versión actual
    [Fact]
    public async Task Deleting_the_current_Version_is_409_cannot_delete_current_version_even_confirmed()
    {
        var (host, lucia, node, _, _, _, v2Id) = await TwoVersionsAsync();
        await using var _ = host;

        var response = await DeleteAsync(host, lucia.Bearer, node, v2Id, new { confirm = true });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("cannot_delete_current_version", await CodeAsync(response));
        Assert.Equal(2, (await VersionsAsync(host, lucia, node)).Count);
    }

    // Escenario: Versión de otro Nodo o inexistente
    [Fact]
    public async Task A_Version_of_another_Node_and_an_unknown_one_answer_the_same_404_version_not_found_when_restoring_and_deleting()
    {
        var (host, lucia, node, _, _, _, _) = await TwoVersionsAsync();
        await using var _ = host;
        var other = await CommitAsync(host, lucia, "otro.txt", Bytes(50, 9), T08);
        var foreign = (await VersionsAsync(host, lucia, other)).Single().Id;

        var restoreForeign = await RestoreAsync(host, lucia.Bearer, node, foreign);
        var restoreUnknown = await RestoreAsync(host, lucia.Bearer, node, Guid.NewGuid());
        var deleteForeign = await DeleteAsync(host, lucia.Bearer, node, foreign, new { confirm = true });
        var deleteUnknown = await DeleteAsync(host, lucia.Bearer, node, Guid.NewGuid(), new { confirm = true });

        foreach (var response in new[] { restoreForeign, restoreUnknown, deleteForeign, deleteUnknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("version_not_found", await CodeAsync(response));
        }
        Assert.Single(await VersionsAsync(host, lucia, other));
    }

    // Escenario: el Nodo está en la papelera
    [Fact]
    public async Task A_file_in_the_trash_is_409_node_in_trash_for_both_operations()
    {
        var (host, lucia, node, _, _, v1Id, _) = await TwoVersionsAsync();
        await using var _ = host;
        await TrashAsync(host, lucia, node);

        var restore = await RestoreAsync(host, lucia.Bearer, node, v1Id);
        var delete = await DeleteAsync(host, lucia.Bearer, node, v1Id, new { confirm = true });

        Assert.Equal((HttpStatusCode.Conflict, "node_in_trash"), (restore.StatusCode, await CodeAsync(restore)));
        Assert.Equal((HttpStatusCode.Conflict, "node_in_trash"), (delete.StatusCode, await CodeAsync(delete)));
        Assert.Equal(1400L, await UsedAsync(host, lucia));
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task A_Token_with_only_read_and_history_is_403_node_action_denied_on_both_operations_and_the_denials_are_audited()
    {
        var (host, lucia, node, _, _, v1Id, _) = await TwoVersionsAsync();
        await using var _ = host;
        var token = await TokenAsync(host, lucia, "read", "history");

        var restore = await RestoreAsync(host, token, node, v1Id);
        var delete = await DeleteAsync(host, token, node, v1Id, new { confirm = true });

        Assert.Equal((HttpStatusCode.Forbidden, "node_action_denied"), (restore.StatusCode, await CodeAsync(restore)));
        Assert.Equal((HttpStatusCode.Forbidden, "node_action_denied"), (delete.StatusCode, await CodeAsync(delete)));
        Assert.Equal(2, (await VersionsAsync(host, lucia, node)).Count);
        // Both denials hit the same Node with the same principal: one aggregated entry that keeps the first attempted action (issue 0089).
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var denials = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "storage.access.denied").ToListAsync();
        Assert.Equal(2, denials.Sum(e => e.RepeatCount));
        var first = Assert.Single(denials);
        Assert.Equal("restore", JsonDocument.Parse(first.DetailsJson).RootElement.GetProperty("data").GetProperty("action").GetString());
    }

    [Fact]
    public async Task A_Token_with_delete_but_not_history_cannot_delete_a_Version()
    {
        var (host, lucia, node, _, _, v1Id, _) = await TwoVersionsAsync();
        await using var _ = host;
        var token = await TokenAsync(host, lucia, "read", "delete");

        var delete = await DeleteAsync(host, token, node, v1Id, new { confirm = true });

        Assert.Equal((HttpStatusCode.Forbidden, "node_action_denied"), (delete.StatusCode, await CodeAsync(delete)));
        Assert.Equal(2, (await VersionsAsync(host, lucia, node)).Count);
    }

    /// <summary>The Versions of a File as stored: the one with <c>IsCurrent</c> must be the first by the order key (SourceMTime, UploadedAt, Id), storage.md 2.4.</summary>
    private static async Task<IReadOnlyList<DeviceCloud.Storage.Domain.FileVersion>> StoredAsync(OidcTestHost host, Guid node)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IFileVersionRepository>().ListAsync(new StorageNodeId(node), default);
    }

    private static void AssertCurrentIsFirstByKey(IReadOnlyList<DeviceCloud.Storage.Domain.FileVersion> stored)
    {
        var first = stored.Aggregate((a, b) => DeviceCloud.Storage.Domain.FileVersion.CompareByKey(a, b) >= 0 ? a : b);
        Assert.True(first.IsCurrent, "The row with IsCurrent is not the first by (SourceMTime, UploadedAt, Id).");
        Assert.Equal(1, stored.Count(v => v.IsCurrent));
    }

    // Decision of 0058 (storage.md 12.6, Q89): max(now, SourceMTime of the current + 1 microsecond). timestamptz keeps microseconds: a tick would be lost on save.
    [Fact]
    public async Task Restoring_over_a_current_Version_with_a_future_mtime_stores_a_strictly_greater_SourceMTime_and_makes_it_the_first_by_key()
    {
        var host = await StartAsync();
        await using var _ = host;
        var lucia = await LuciaAsync(host);
        var future = new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var node = await CommitAsync(host, lucia, "futuro.txt", Bytes(300, 7), T08);
        await CommitAsync(host, lucia, "futuro.txt", Bytes(200, 8), future);
        var before = await StoredAsync(host, node);
        var v1Id = before.Single(v => !v.IsCurrent).Id.Value;
        var currentMTime = before.Single(v => v.IsCurrent).SourceMTime;

        var response = await RestoreAsync(host, lucia.Bearer, node, v1Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var restored = (await JsonAsync(response)).GetProperty("versionId").GetGuid();
        var stored = await StoredAsync(host, node);
        var v3 = stored.Single(v => v.Id.Value == restored);
        Assert.True(v3.SourceMTime > currentMTime, $"{v3.SourceMTime:O} is not greater than {currentMTime:O}");
        Assert.True(v3.IsCurrent);
        AssertCurrentIsFirstByKey(stored);
    }

    // Escenario: borrar una Versión anterior, confirmada con ?confirm=true (as 0059)
    [Fact]
    public async Task Deleting_accepts_confirm_true_in_the_query_and_confirm_false_in_the_query_is_confirmation_required()
    {
        var (host, lucia, node, _, _, v1Id, _) = await TwoVersionsAsync();
        await using var _ = host;

        var denied = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{node}/versions/{v1Id}?confirm=false", null, lucia.Bearer);
        var accepted = await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{node}/versions/{v1Id}?confirm=true", null, lucia.Bearer);

        Assert.Equal((HttpStatusCode.Conflict, "confirmation_required"), (denied.StatusCode, await CodeAsync(denied)));
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        Assert.Single(await VersionsAsync(host, lucia, node));
    }

    // Escenario: restaurar sin cuota, con el Espacio al 100 %
    [Fact]
    public async Task Restoring_in_a_Space_at_100_percent_is_507_and_the_100_warning_is_not_published_again()
    {
        var (host, lucia, node, _, _, v1Id, _) = await TwoVersionsAsync();
        await using var _ = host;
        var set = await SendAsync(host, HttpMethod.Put, $"/api/spaces/{lucia.Space}/quota", new { quotaBytes = 1400L }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);

        var first = await RestoreAsync(host, lucia.Bearer, node, v1Id);
        var second = await RestoreAsync(host, lucia.Bearer, node, v1Id);

        Assert.Equal((HttpStatusCode.InsufficientStorage, HttpStatusCode.InsufficientStorage), (first.StatusCode, second.StatusCode));
        Assert.Equal(1400L, await UsedAsync(host, lucia));
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var warned = (await scope.ServiceProvider.GetRequiredService<IUsageCounterStore>().GetAsync(UsageScope.ForSpace(new DeviceCloud.Storage.Domain.SpaceId(lucia.Space)), default)).WarnedThreshold;
        Assert.Equal(100, warned);
        Assert.Equal(2, (await AuditAsync(host, "storage.quota.exceeded")).Count);
    }

    // Escenario: concurrencia con commits y papelera, sin 5xx
    [Fact]
    public async Task Concurrent_restores_deletes_commits_and_trash_never_answer_5xx_and_leave_the_current_first_by_key_and_exact_counters()
    {
        var (host, lucia, node, _, _, v1Id, v2Id) = await TwoVersionsAsync();
        await using var _ = host;
        var third = await CommitAsync(host, lucia, "doc.txt", Bytes(700, 3), T08.AddHours(2));
        Assert.Equal(node, third);

        // Phase 1: restores of V1 and V2, the deletion of V1 and new commits over the same File.
        var restores = new System.Collections.Concurrent.ConcurrentBag<HttpStatusCode>();
        var deletes = new System.Collections.Concurrent.ConcurrentBag<(HttpStatusCode Status, string? Code)>();
        var commits = new System.Collections.Concurrent.ConcurrentBag<CommitVersionResult>();
        var tasks = new List<Task>();
        for (var i = 0; i < 4; i++)
        {
            tasks.Add(Task.Run(async () => restores.Add((await RestoreAsync(host, lucia.Bearer, node, v1Id)).StatusCode)));
            tasks.Add(Task.Run(async () => restores.Add((await RestoreAsync(host, lucia.Bearer, node, v2Id)).StatusCode)));
            tasks.Add(Task.Run(async () =>
            {
                var response = await DeleteAsync(host, lucia.Bearer, node, v1Id, new { confirm = true });
                deletes.Add((response.StatusCode, response.StatusCode == HttpStatusCode.NoContent ? null : await CodeAsync(response)));
            }));
            var seed = 100 + i;
            tasks.Add(Task.Run(async () => commits.Add(await TryCommitAsync(host, lucia, "doc.txt", Bytes(300 + seed, seed), T08.AddHours(3 + seed)))));
        }
        await Task.WhenAll(tasks);

        var phaseOne = restores.Concat(deletes.Select(d => d.Status)).ToList();
        Assert.DoesNotContain(phaseOne, s => (int)s >= 500);
        Assert.Contains(HttpStatusCode.Created, restores);
        Assert.Contains(HttpStatusCode.NoContent, deletes.Select(d => d.Status));
        Assert.All(restores, s => Assert.Contains(s, new[] { HttpStatusCode.Created, HttpStatusCode.NotFound, HttpStatusCode.Conflict }));
        Assert.All(deletes, d => Assert.Contains(d, new (HttpStatusCode, string?)[] { (HttpStatusCode.NoContent, null), (HttpStatusCode.NotFound, "version_not_found") }));
        Assert.Equal(4, commits.Count);
        Assert.All(commits, c => Assert.IsType<CommitVersionResult.Created>(c));

        // Phase 2: the restore of V2 (never deleted) races with the trash of the File, in several Files.
        var files = new List<Guid> { node };
        for (var i = 0; i < 6; i++)
        {
            var name = $"carrera{i}.txt";
            var id = await CommitAsync(host, lucia, name, Bytes(100 + i, 200 + i), T08);
            await CommitAsync(host, lucia, name, Bytes(150 + i, 300 + i), T08.AddHours(1));
            await CommitAsync(host, lucia, name, Bytes(120 + i, 400 + i), T08.AddHours(2));
            var rows = await StoredAsync(host, id);
            var target = rows.Single(v => v.SourceMTime == T08.AddHours(1)).Id.Value;
            files.Add(id);

            using var gate = new ManualResetEventSlim(false);
            var restoring = Task.Run(async () => { gate.Wait(); return await RestoreAsync(host, lucia.Bearer, id, target); });
            var trashing = Task.Run(() => { gate.Wait(); return TrashAsync(host, lucia, id); });
            await Task.Delay(20);
            gate.Set();
            var response = await restoring;
            await trashing;

            if (response.StatusCode == HttpStatusCode.Created)
                continue;
            Assert.Equal((HttpStatusCode.Conflict, "node_in_trash"), (response.StatusCode, await CodeAsync(response)));
        }

        var total = 0L;
        foreach (var file in files)
        {
            var stored = await StoredAsync(host, file);
            AssertCurrentIsFirstByKey(stored);
            total += stored.Sum(v => v.Size);
        }
        Assert.Equal(total, await UsedAsync(host, lucia));
        Assert.Equal(total, await UserUsedAsync(host, lucia));
    }
}
