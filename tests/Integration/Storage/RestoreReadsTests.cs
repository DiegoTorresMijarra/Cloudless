using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0183: the restore reads facade with the real Host, PostgreSQL and the file system Blob store (storage.md 13.2).
/// </summary>
public sealed class RestoreReadsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private static readonly DateTimeOffset Source = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed record World(OidcTestHost Host, Guid Lucia, string Bearer, Guid Root, Guid DeviceId, Guid DeviceRoot) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<World> StartAsync(Dictionary<string, string>? settings = null)
    {
        var database = $"restore_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var all = new Dictionary<string, string>(settings ?? []) { ["Identity:RateLimitPerMinute"] = "1000" };
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: all);
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var root = (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid();
        var bearer = await LoginAsync(host, "lucia");

        var code = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, bearer);
        var linked = await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LinkGrant, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api",
            ["link_code"] = (await JsonAsync(code)).GetProperty("code").GetString()!, ["device_name"] = "Portátil", ["platform"] = "linux",
        }));
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        var device = (await JsonAsync(linked)).GetProperty("device_id").GetGuid();
        var deviceRoot = Assert.Single(await InScopeAsync(host, sp => sp.GetRequiredService<INodeRepository>().ListDeviceRootIdsAsync(new DeviceId(device), Ct)));
        return new World(host, lucia.Value, bearer, root, device, deviceRoot.Value);
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static CurrentPrincipal AsUser(Guid user) =>
        new(PrincipalType.User, user, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private static CurrentPrincipal AsDevice(World w) =>
        new(PrincipalType.Device, w.DeviceId, w.Lucia, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

    private static Task<T> Reads<T>(World w, Func<IStorageRestoreReads, Task<T>> action) =>
        InScopeAsync(w.Host, sp => action(sp.GetRequiredService<IStorageRestoreReads>()));

    private static async Task<Guid> FolderAsync(World w, Guid parent, string name) =>
        (await InScopeAsync(w.Host, sp => sp.GetRequiredService<NodeUseCases>().CreateFolderAsync(AsUser(w.Lucia), parent, name, null, Ct))).Id;

    private static Task<TrashedNode> TrashAsync(World w, Guid node) =>
        InScopeAsync(w.Host, sp => sp.GetRequiredService<NodeTrash>().TrashAsync(AsUser(w.Lucia), node, null, Ct));

    private static async Task<CommitVersionResult.Created> CommitAsync(World w, Guid parent, string name, byte[] content, int sourceDay = 1, bool makeCurrent = false)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        Assert.True(await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, Ct) is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent);
        var result = await ingestion.CommitVersionAsync(AsUser(w.Lucia),
            new CommitVersionRequest(parent, name, hash, content.Length, Source.AddDays(sourceDay), null, MakeCurrent: makeCurrent), Ct);
        return Assert.IsType<CommitVersionResult.Created>(result);
    }

    private static Task<IReadOnlyList<FileVersion>> VersionsAsync(World w, Guid node) =>
        InScopeAsync(w.Host, sp => sp.GetRequiredService<IFileVersionRepository>().ListAsync(new NodeId(node), Ct));

    private static async Task<List<RestoreEntry>> ListAllAsync(World w, CurrentPrincipal principal, Guid node, int limit, bool includeTrash = false,
        DateTimeOffset? at = null, List<int>? pageSizes = null)
    {
        var all = new List<RestoreEntry>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var current = cursor;
            var page = Assert.IsType<RestoreListingPage.Listed>(
                await Reads(w, r => r.ListAsync(principal, node, true, at, includeTrash, current, limit, Ct)));
            pageSizes?.Add(page.Items.Count);
            all.AddRange(page.Items);
            cursor = page.NextCursor;
            Assert.True(++pages < 100, "The listing does not end.");
        } while (cursor is not null);
        return all;
    }

    private static async Task<List<(string Outcome, string? Action)>> DenialsAsync(World w) =>
        (await InScopeAsync(w.Host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == StorageAuditActions.AccessDenied).OrderBy(e => e.At).ToListAsync()))
        .Select(e => JsonDocument.Parse(e.DetailsJson).RootElement)
        .Select(d => (d.GetProperty("outcome").GetString()!, d.GetProperty("data").GetProperty("action").GetString()))
        .ToList();

    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public async Task A_Device_resolves_and_lists_its_subtree_in_a_stable_order_across_pages()
    {
        await using var w = await StartAsync();
        var docs = await FolderAsync(w, w.DeviceRoot, "Docs");
        var y2025 = await FolderAsync(w, docs, "2025");
        await FolderAsync(w, docs, "vacía");
        var a = await CommitAsync(w, docs, "a.txt", Bytes(10, 1));
        var b = await CommitAsync(w, y2025, "b.txt", Bytes(20, 2));
        foreach (var i in Enumerable.Range(0, 7))
            await CommitAsync(w, i % 2 == 0 ? docs : y2025, $"f{i}.txt", Bytes(5, 10 + i));

        var resolved = Assert.IsType<RestoreResolveResult.Found>(
            await Reads(w, r => r.ResolvePathAsync(AsDevice(w), w.DeviceRoot, ["DOCS"], false, Ct)));
        Assert.Equal((docs, "Docs"), (resolved.NodeId, resolved.Path));

        var whole = await ListAllAsync(w, AsDevice(w), docs, 1000);
        var sizes = new List<int>();
        var paged = await ListAllAsync(w, AsDevice(w), docs, 3, pageSizes: sizes);

        Assert.Equal(12, whole.Count);
        Assert.Equal(whole.Select(e => e.RelativePath), paged.Select(e => e.RelativePath));
        Assert.Equal([3, 3, 3, 3], sizes);
        Assert.Equal("", whole[0].RelativePath);
        var depths = whole.Skip(1).Select(e => e.RelativePath.Count(c => c == '/')).ToList();
        Assert.Equal(depths.Order(), depths);
        var entry = whole.Single(e => e.RelativePath == "2025/b.txt");
        Assert.Equal((b.NodeId, (Guid?)b.VersionId, (long?)20, (int?)1), (entry.NodeId, entry.VersionId, entry.Size, entry.VersionCount));
        Assert.Contains(whole, e => e.NodeId == a.NodeId && e.RelativePath == "a.txt");
        Assert.Empty(await DenialsAsync(w));
    }

    [Fact]
    public async Task A_scan_limit_gives_incomplete_pages_that_continue_with_the_cursor()
    {
        await using var w = await StartAsync(new() { ["Storage:RestoreListingMaxScan"] = "500" });
        var docs = await FolderAsync(w, w.DeviceRoot, "Docs");
        foreach (var i in Enumerable.Range(0, 520))
            await FolderAsync(w, docs, $"d{i:000}");

        var sizes = new List<int>();
        var all = await ListAllAsync(w, AsDevice(w), docs, 1000, pageSizes: sizes);

        Assert.Equal(521, all.Count);
        Assert.Equal(521, all.Select(e => e.NodeId).Distinct().Count());
        Assert.True(sizes.Count >= 2);
        Assert.All(sizes, size => Assert.True(size <= 501));
    }

    [Fact]
    public async Task At_takes_the_newest_by_source_date_among_the_versions_uploaded_until_then()
    {
        await using var w = await StartAsync();
        var docs = await FolderAsync(w, w.DeviceRoot, "Docs");
        var v1 = await CommitAsync(w, docs, "c.txt", Bytes(1, 1), sourceDay: 10);
        var second = await CommitAsync(w, docs, "c.txt", Bytes(2, 2), sourceDay: 20);
        var backfill = await CommitAsync(w, docs, "c.txt", Bytes(3, 3), sourceDay: 5);
        var made = await CommitAsync(w, docs, "c.txt", Bytes(4, 4), sourceDay: 3, makeCurrent: true);
        var versions = await VersionsAsync(w, v1.NodeId);
        DateTimeOffset Uploaded(Guid id) => versions.Single(x => x.Id.Value == id).UploadedAt;

        var now = await ListAllAsync(w, AsUser(w.Lucia), docs, 100);
        var atEnd = await ListAllAsync(w, AsUser(w.Lucia), docs, 100, at: Uploaded(made.VersionId));
        var atBackfill = await ListAllAsync(w, AsUser(w.Lucia), docs, 100, at: Uploaded(backfill.VersionId));
        var atFirst = await ListAllAsync(w, AsUser(w.Lucia), docs, 100, at: Uploaded(v1.VersionId));
        var before = await ListAllAsync(w, AsUser(w.Lucia), docs, 100, at: Uploaded(v1.VersionId).AddSeconds(-1));

        Guid? Of(List<RestoreEntry> entries) => entries.Single(e => e.RelativePath == "c.txt").VersionId;
        Assert.Equal(made.VersionId, Of(now));
        Assert.Equal(made.VersionId, Of(atEnd));
        Assert.Equal(second.VersionId, Of(atBackfill));
        Assert.Equal(v1.VersionId, Of(atFirst));
        Assert.DoesNotContain(before, e => e.RelativePath == "c.txt");
    }

    [Fact]
    public async Task Trash_is_hidden_without_includeTrash_and_readable_and_untouched_with_it()
    {
        await using var w = await StartAsync();
        var docs = await FolderAsync(w, w.DeviceRoot, "Docs");
        var y2025 = await FolderAsync(w, docs, "2025");
        var content = Bytes(100, 3);
        var b = await CommitAsync(w, y2025, "b.txt", content);
        await TrashAsync(w, y2025);

        Assert.IsType<RestoreResolveResult.NotFound>(
            await Reads(w, r => r.ResolvePathAsync(AsDevice(w), w.DeviceRoot, ["Docs", "2025"], false, Ct)));
        Assert.Equal([""], (await ListAllAsync(w, AsDevice(w), docs, 100)).Select(e => e.RelativePath));
        var withTrash = await ListAllAsync(w, AsDevice(w), docs, 100, includeTrash: true);
        Assert.Equal(["", "2025", "2025/b.txt"], withTrash.Select(e => e.RelativePath));
        Assert.All(withTrash.Skip(1), e => Assert.True(e.Trashed && e.TrashedAt is not null));
        var opened = Assert.IsType<VersionReadResult.Found>(await Reads(w, r => r.OpenVersionAsync(AsDevice(w), b.VersionId, Ct)));
        Assert.True(opened.Trashed);
        await using (var stream = await opened.OpenRead(null, Ct))
        {
            var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            Assert.Equal(content, buffer.ToArray());
        }
        var node = await InScopeAsync(w.Host, sp => sp.GetRequiredService<INodeRepository>().GetAsync(new NodeId(b.NodeId), Ct));
        Assert.Equal(NodeState.Trashed, node!.State);
    }

    [Fact]
    public async Task Content_is_read_whole_and_by_range_and_a_missing_Blob_answers_BlobMissing()
    {
        await using var w = await StartAsync();
        var docs = await FolderAsync(w, w.DeviceRoot, "Docs");
        var content = Bytes(1_000_000, 4);
        var file = await CommitAsync(w, docs, "big.bin", content);

        var found = Assert.IsType<VersionReadResult.Found>(await Reads(w, r => r.OpenVersionAsync(AsDevice(w), file.VersionId, Ct)));
        Assert.Equal((1_000_000L, Convert.ToHexStringLower(SHA256.HashData(content)), file.NodeId), (found.Size, found.ContentHash, found.NodeId));
        await using (var range = await found.OpenRead(new VersionRange(1000, 500), Ct))
        {
            var buffer = new MemoryStream();
            await range.CopyToAsync(buffer);
            Assert.Equal(content.AsSpan(1000, 500).ToArray(), buffer.ToArray());
        }

        var hash = new BlobHash(found.ContentHash);
        await InScopeAsync(w.Host, async sp =>
        {
            await sp.GetRequiredService<IBlobStore>().DeleteAsync(hash, Ct);
            return true;
        });

        Assert.IsType<VersionReadResult.BlobMissing>(await Reads(w, r => r.OpenVersionAsync(AsDevice(w), file.VersionId, Ct)));
        var missing = await InScopeAsync(w.Host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .CountAsync(e => e.Action == StorageAuditActions.GcBlobMissing));
        Assert.Equal(1, missing);
    }

    [Fact]
    public async Task Reading_without_history_gives_only_the_current_version_and_denies_the_older_one()
    {
        await using var w = await StartAsync();
        var shared = await FolderAsync(w, w.Root, "Compartida");
        var v1 = await CommitAsync(w, shared, "a.txt", Bytes(4, 1), sourceDay: 1);
        var v2 = await CommitAsync(w, shared, "a.txt", Bytes(4, 2), sourceDay: 2);
        var pablo = await SeedUserAsync(w.Host, "pablo", IdentityRole.User);
        var granted = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{shared}/acl/entries/user/{pablo.Value}",
            new { allow = new[] { "read" }, deny = Array.Empty<string>() }, w.Bearer);
        Assert.True(granted.IsSuccessStatusCode, $"ACL: {granted.StatusCode}");

        Assert.IsType<VersionReadResult.NotFound>(await Reads(w, r => r.OpenVersionAsync(AsUser(pablo.Value), v1.VersionId, Ct)));
        var listed = Assert.IsType<RestoreVersionsResult.Found>(
            await Reads(w, r => r.ListVersionsAsync(AsUser(pablo.Value), v1.NodeId, false, Ct)));
        Assert.Equal([v2.VersionId], listed.Versions.Select(v => v.VersionId));
        Assert.IsType<VersionReadResult.Found>(await Reads(w, r => r.OpenVersionAsync(AsUser(pablo.Value), v2.VersionId, Ct)));
        Assert.Equal([("Denied", (string?)"history")], await DenialsAsync(w));

        var owner = Assert.IsType<RestoreVersionsResult.Found>(
            await Reads(w, r => r.ListVersionsAsync(AsUser(w.Lucia), v1.NodeId, false, Ct)));
        Assert.Equal([v2.VersionId, v1.VersionId], owner.Versions.Select(v => v.VersionId));
    }

    [Fact]
    public async Task A_Device_does_not_see_outside_its_DeviceRoots_and_a_tampered_cursor_is_invalid()
    {
        await using var w = await StartAsync();
        var outside = await FolderAsync(w, w.Root, "Privado");
        var secret = await CommitAsync(w, outside, "secret.txt", Bytes(8, 5));
        var docs = await FolderAsync(w, w.DeviceRoot, "Docs");
        await FolderAsync(w, docs, "a");
        await FolderAsync(w, docs, "b");

        Assert.IsType<VersionReadResult.NotFound>(await Reads(w, r => r.OpenVersionAsync(AsDevice(w), secret.VersionId, Ct)));
        Assert.IsType<RestoreListingPage.NotFound>(await Reads(w, r => r.ListAsync(AsDevice(w), outside, true, null, false, null, 100, Ct)));
        Assert.Equal([("Denied", (string?)"read"), ("Denied", "read")], await DenialsAsync(w));

        var page = Assert.IsType<RestoreListingPage.Listed>(await Reads(w, r => r.ListAsync(AsDevice(w), docs, true, null, false, null, 1, Ct)));
        var cursor = page.NextCursor!.ToCharArray();
        cursor[10] = cursor[10] == 'A' ? 'B' : 'A';
        Assert.IsType<RestoreListingPage.InvalidCursor>(
            await Reads(w, r => r.ListAsync(AsDevice(w), docs, true, null, false, new string(cursor), 1, Ct)));
    }

    [Fact]
    public async Task The_queries_give_the_Node_of_a_Version()
    {
        await using var w = await StartAsync();
        var file = await CommitAsync(w, w.DeviceRoot, "a.txt", Bytes(3, 6));

        var found = await InScopeAsync(w.Host, sp => sp.GetRequiredService<IStorageQueries>().GetVersionNodeIdAsync(file.VersionId, Ct));
        var missing = await InScopeAsync(w.Host, sp => sp.GetRequiredService<IStorageQueries>().GetVersionNodeIdAsync(Guid.NewGuid(), Ct));

        Assert.Equal(file.NodeId, found);
        Assert.Null(missing);
    }
}
