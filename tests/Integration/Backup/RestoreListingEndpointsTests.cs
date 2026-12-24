using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0184 (backup.md 15.4, protocolo-backup.md 8.3): two Devices of one user and one of another over the real Host, PostgreSQL and the
/// file system Blob store. The case of an ACL without history is in a shared Space of another user.
/// </summary>
public sealed partial class RestoreEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private static readonly DateTimeOffset Source = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed record Device(Guid Id, string Bearer, Guid Root, string LinkCode, string RefreshToken);

    private sealed class Reach : IDeviceReachContributor
    {
        public List<Guid> Roots { get; } = [];

        public Task<IReadOnlyCollection<Guid>> GetReachRootsAsync(Guid deviceId, CancellationToken ct) => Task.FromResult<IReadOnlyCollection<Guid>>(Roots);
    }

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required string Pwa { get; init; }
        public required string Admin { get; init; }
        public required Device Portatil { get; init; }
        public required Device Movil { get; init; }
        public required Device Ajeno { get; init; }
        public required Reach Reach { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync(Dictionary<string, string>? settings = null, Action<IServiceCollection>? extra = null)
    {
        var database = $"restorehttp_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var reach = new Reach();
        var all = new Dictionary<string, string>(settings ?? []) { ["Identity:RateLimitPerMinute"] = "1000" };
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: all,
            configureServices: s =>
            {
                s.AddSingleton<IDeviceReachContributor>(reach);
                extra?.Invoke(s);
            });
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var marta = (await SeedUserAsync(host, "marta", IdentityRole.User)).Value;
        foreach (var user in new[] { lucia, marta })
            await InScopeAsync(host, sp => sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(user, Ct));
        var pwa = await LoginAsync(host, "lucia");

        return new World
        {
            Host = host, Lucia = lucia, Pwa = pwa, Admin = await LoginAsync(host, "root"), Reach = reach,
            Portatil = await LinkAsync(host, pwa, "Portátil"),
            Movil = await LinkAsync(host, pwa, "Móvil"),
            Ajeno = await LinkAsync(host, await LoginAsync(host, "marta"), "Ajeno"),
        };
    }

    private static async Task<Device> LinkAsync(OidcTestHost host, string userBearer, string name)
    {
        var code = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, userBearer);
        var linkCode = (await JsonAsync(code)).GetProperty("code").GetString()!;
        var linked = await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LinkGrant, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api",
            ["link_code"] = linkCode, ["device_name"] = name, ["platform"] = "linux",
        }));
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        var body = await JsonAsync(linked);
        var id = body.GetProperty("device_id").GetGuid();
        var root = Assert.Single(await InScopeAsync(host, sp => sp.GetRequiredService<INodeRepository>().ListDeviceRootIdsAsync(new DeviceId(id), Ct)));
        return new Device(id, body.GetProperty("access_token").GetString()!, root.Value, linkCode, body.GetProperty("refresh_token").GetString()!);
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static CurrentPrincipal AsUser(Guid user) =>
        new(PrincipalType.User, user, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private static async Task<Guid> FolderAsync(World w, Guid parent, string name) =>
        (await InScopeAsync(w.Host, sp => sp.GetRequiredService<NodeUseCases>().CreateFolderAsync(AsUser(w.Lucia), parent, name, null, Ct))).Id;

    private static Task<TrashedNode> TrashAsync(World w, Guid node) =>
        InScopeAsync(w.Host, sp => sp.GetRequiredService<NodeTrash>().TrashAsync(AsUser(w.Lucia), node, null, Ct));

    private static async Task<CommitVersionResult.Created> CommitAsync(World w, Guid parent, string name, byte[] content, int day = 1)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        Assert.True(await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, Ct) is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent);
        var result = await ingestion.CommitVersionAsync(AsUser(w.Lucia),
            new CommitVersionRequest(parent, name, hash, content.Length, Source.AddDays(day), null), Ct);
        return Assert.IsType<CommitVersionResult.Created>(result);
    }

    /// <summary>A shared Space of lucia with a Job of the Portátil on it: the DeviceRoot the Job creates there.</summary>
    private static async Task<Guid> SharedRootAsync(World w, string name)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = w.Lucia }, w.Admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var spaceRoot = (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid();
        var body = new
        {
            deviceId = w.Portatil.Id, name, targetFolderId = spaceRoot,
            sources = new[] { new { name, clientPath = "/home/lucia/" + name } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        };
        var job = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", body, w.Pwa);
        Assert.Equal(HttpStatusCode.Created, job.StatusCode);
        var roots = await InScopeAsync(w.Host, sp => sp.GetRequiredService<INodeRepository>().ListDeviceRootIdsAsync(new DeviceId(w.Portatil.Id), Ct));
        return await InScopeAsync(w.Host, async sp =>
        {
            var storage = sp.GetRequiredService<IStorageQueries>();
            foreach (var root in roots)
                if (await storage.IsInSubtreeAsync(root.Value, [spaceRoot], Ct)) return root.Value;
            throw new InvalidOperationException("The Job created no DeviceRoot in the Space.");
        });
    }

    private static async Task<HttpResponseMessage> RequestAsync(World w, HttpMethod method, string path, string bearer, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", bearer);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return await w.Host.SecureClient().SendAsync(request);
    }

    private static Task<HttpResponseMessage> RootsAsync(World w, string bearer) =>
        RequestAsync(w, HttpMethod.Get, "/api/backup/device/restore/roots", bearer);

    private static Task<HttpResponseMessage> ListingAsync(World w, string bearer, Guid root, string? path = null, bool recursive = false,
        string? at = null, bool includeTrash = false, string? cursor = null, int? limit = null) =>
        RequestAsync(w, HttpMethod.Post, "/api/backup/device/restore/listing", bearer,
            new { rootNodeId = root, path, recursive, at, includeTrash, cursor, limit });

    private static Task<HttpResponseMessage> VersionsAsync(World w, string bearer, Guid node, string query = "") =>
        RequestAsync(w, HttpMethod.Get, $"/api/backup/device/restore/files/{node}/versions{query}", bearer);

    private static async Task<List<JsonElement>> ItemsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("items").EnumerateArray().ToList();
    }

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
    }

    private static async Task<List<(string Outcome, Guid? NodeId, Guid? TargetId, string? Operation)>> DenialsAsync(World w) =>
        (await InScopeAsync(w.Host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "backup.access.denied").OrderBy(e => e.At).ToListAsync()))
        .Select(e => (e.Outcome.ToString()!.ToLowerInvariant(), e.NodeId, e.TargetId,
            JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("data").GetProperty("operation").GetString()))
        .ToList();

    // Escenario: lista de raices
    [Fact]
    public async Task The_roots_are_the_active_DeviceRoots_of_the_Device_with_the_name_of_their_Space()
    {
        await using var w = await StartAsync();
        var family = await SharedRootAsync(w, "Familia");
        var old = await SharedRootAsync(w, "Viejo");
        await TrashAsync(w, old);

        var response = await RootsAsync(w, w.Portatil.Bearer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var roots = (await JsonAsync(response)).GetProperty("roots").EnumerateArray().ToList();
        Assert.Equal(new[] { family, w.Portatil.Root }.Order(), roots.Select(r => r.GetProperty("nodeId").GetGuid()).Order());
        var shared = roots.Single(r => r.GetProperty("nodeId").GetGuid() == family);
        Assert.Equal(("Familia", "shared", "Portátil"), (shared.GetProperty("spaceName").GetString(), shared.GetProperty("spaceKind").GetString(),
            shared.GetProperty("name").GetString()));
        var personal = roots.Single(r => r.GetProperty("nodeId").GetGuid() == w.Portatil.Root);
        Assert.Equal("personal", personal.GetProperty("spaceKind").GetString());
        Assert.False(string.IsNullOrEmpty(personal.GetProperty("spaceName").GetString()));
        Assert.Empty(await DenialsAsync(w));
    }

    // Escenario: listado y Versiones de un archivo
    [Fact]
    public async Task A_folder_is_listed_and_a_File_shows_its_Versions_with_the_current_one()
    {
        await using var w = await StartAsync();
        var docs = await FolderAsync(w, w.Portatil.Root, "Docs");
        var v1 = await CommitAsync(w, docs, "a.txt", "uno"u8.ToArray(), day: 1);
        var v2 = await CommitAsync(w, docs, "a.txt", "dos2"u8.ToArray(), day: 2);
        var third = "tres3"u8.ToArray();
        var v3 = await CommitAsync(w, docs, "a.txt", third, day: 3);
        var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(third));

        var listed = await ListingAsync(w, w.Portatil.Bearer, w.Portatil.Root, "Docs");

        var body = await JsonAsync(listed);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Equal((docs, "folder", "Docs"), (body.GetProperty("base").GetProperty("nodeId").GetGuid(),
            body.GetProperty("base").GetProperty("kind").GetString(), body.GetProperty("base").GetProperty("path").GetString()));
        var file = body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("kind").GetString() == "file");
        Assert.Equal((v1.NodeId, "a.txt", v3.VersionId, 3, hash, 5L), (file.GetProperty("nodeId").GetGuid(), file.GetProperty("relativePath").GetString(),
            file.GetProperty("versionId").GetGuid(), file.GetProperty("versionCount").GetInt32(), file.GetProperty("sha256").GetString(),
            file.GetProperty("size").GetInt64()));
        Assert.False(file.GetProperty("trashed").GetBoolean());

        var versions = await VersionsAsync(w, w.Portatil.Bearer, v1.NodeId);

        Assert.Equal(HttpStatusCode.OK, versions.StatusCode);
        var list = await JsonAsync(versions);
        Assert.Equal("Docs/a.txt", list.GetProperty("path").GetString());
        Assert.False(list.GetProperty("trashed").GetBoolean());
        var all = list.GetProperty("versions").EnumerateArray().ToList();
        Assert.Equal(new[] { v1.VersionId, v2.VersionId, v3.VersionId }.Order(), all.Select(v => v.GetProperty("versionId").GetGuid()).Order());
        var current = Assert.Single(all, v => v.GetProperty("isCurrent").GetBoolean());
        Assert.Equal((v3.VersionId, hash), (current.GetProperty("versionId").GetGuid(), current.GetProperty("sha256").GetString()));
    }

    // Escenario: incluir la papelera
    [Fact]
    public async Task The_trash_is_listed_only_with_includeTrash_and_stays_trashed()
    {
        await using var w = await StartAsync();
        var docs = await FolderAsync(w, w.Portatil.Root, "Docs");
        var old = await CommitAsync(w, docs, "viejo.txt", "v"u8.ToArray());
        await TrashAsync(w, old.NodeId);

        var hidden = await ItemsAsync(await ListingAsync(w, w.Portatil.Bearer, w.Portatil.Root, "Docs"));
        var shown = await ItemsAsync(await ListingAsync(w, w.Portatil.Bearer, w.Portatil.Root, "Docs", includeTrash: true));

        Assert.DoesNotContain(hidden, i => i.GetProperty("nodeId").GetGuid() == old.NodeId);
        var entry = shown.Single(i => i.GetProperty("nodeId").GetGuid() == old.NodeId);
        Assert.True(entry.GetProperty("trashed").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, entry.GetProperty("trashedAt").ValueKind);
        await AssertCodeAsync(await VersionsAsync(w, w.Portatil.Bearer, old.NodeId), HttpStatusCode.NotFound, "node_not_found");
        var versions = await VersionsAsync(w, w.Portatil.Bearer, old.NodeId, "?includeTrash=true");
        Assert.Equal(HttpStatusCode.OK, versions.StatusCode);
        Assert.True((await JsonAsync(versions)).GetProperty("trashed").GetBoolean());
        var state = await InScopeAsync(w.Host, sp => sp.GetRequiredService<IStorageQueries>().GetNodeLocationAsync(old.NodeId, Ct));
        Assert.Equal(StorageNodeState.Trashed, state!.State);
    }

    [Fact]
    public async Task Bad_input_is_400_with_its_code()
    {
        await using var w = await StartAsync(new() { ["Backup:RestoreListingPageMax"] = "100" });
        var docs = await FolderAsync(w, w.Portatil.Root, "Docs");
        var file = await CommitAsync(w, docs, "a.txt", "a"u8.ToArray());
        var bearer = w.Portatil.Bearer;
        var root = w.Portatil.Root;

        await AssertCodeAsync(await ListingAsync(w, bearer, root, "Docs/../Otro"), HttpStatusCode.BadRequest, "invalid_path");
        await AssertCodeAsync(await ListingAsync(w, bearer, root, at: "2099-01-01T00:00:00Z"), HttpStatusCode.BadRequest, "invalid_at");
        await AssertCodeAsync(await ListingAsync(w, bearer, root, at: "ayer"), HttpStatusCode.BadRequest, "invalid_at");
        await AssertCodeAsync(await ListingAsync(w, bearer, root, cursor: "no-es-un-cursor"), HttpStatusCode.BadRequest, "invalid_cursor");
        await AssertCodeAsync(await ListingAsync(w, bearer, root, limit: 101), HttpStatusCode.BadRequest, "invalid_query");
        await AssertCodeAsync(await RequestAsync(w, HttpMethod.Post, "/api/backup/device/restore/listing", bearer, "x"),
            HttpStatusCode.BadRequest, "invalid_request");
        await AssertCodeAsync(await VersionsAsync(w, bearer, docs), HttpStatusCode.BadRequest, "not_a_file");
        Assert.Equal(HttpStatusCode.OK, (await VersionsAsync(w, bearer, file.NodeId)).StatusCode);
    }

    // Escenarios: raiz de otro Dispositivo del mismo usuario, de otro usuario y retirada
    [Fact]
    public async Task A_root_that_is_not_an_active_DeviceRoot_of_the_Device_is_404_and_audited()
    {
        await using var w = await StartAsync();
        var old = await SharedRootAsync(w, "Viejo");
        await TrashAsync(w, old);
        var bearer = w.Portatil.Bearer;
        // A contributor of reach (ADR-0033) widens what Authorization lets the Device read, never what it can restore.
        w.Reach.Roots.Add(w.Movil.Root);

        await AssertCodeAsync(await ListingAsync(w, bearer, w.Movil.Root), HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await ListingAsync(w, bearer, w.Ajeno.Root), HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await ListingAsync(w, bearer, old, includeTrash: true), HttpStatusCode.NotFound, "node_not_found");
        var roots = (await JsonAsync(await RootsAsync(w, bearer))).GetProperty("roots").EnumerateArray().Select(r => r.GetProperty("nodeId").GetGuid());
        Assert.Equal([w.Portatil.Root], roots);

        var denials = await DenialsAsync(w);
        Assert.Equal(new Guid?[] { w.Movil.Root, w.Ajeno.Root, old }.Order(), denials.Select(d => d.NodeId).Order());
        Assert.All(denials, d => Assert.Equal(("denied", (Guid?)w.Portatil.Id, "backup.restore.listing"), (d.Outcome, d.TargetId, d.Operation)));
    }

    // Escenario: un archivo que no esta bajo ningun DeviceRoot
    [Fact]
    public async Task A_File_outside_the_DeviceRoots_is_404_even_when_Authorization_would_let_the_Device_read_it()
    {
        await using var w = await StartAsync();
        var personalRoot = (await InScopeAsync(w.Host, sp => sp.GetRequiredService<IStorageQueries>().GetAncestorIdsAsync(w.Portatil.Root, Ct)))[^1];
        Assert.NotEqual(w.Portatil.Root, personalRoot);
        var photos = await FolderAsync(w, personalRoot, "Fotos");
        var outside = await CommitAsync(w, photos, "f.jpg", "f"u8.ToArray());
        w.Reach.Roots.Add(photos);
        var moved = await CommitAsync(w, w.Portatil.Root, "movido.txt", "m"u8.ToArray());
        await InScopeAsync(w.Host, sp => sp.GetRequiredService<NodeMoves>()
            .UpdateAsync(AsUser(w.Lucia), moved.NodeId, new UpdateNodeCommand(null, photos, Confirm: true), null, Ct).ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }, Ct));

        await AssertCodeAsync(await VersionsAsync(w, w.Portatil.Bearer, outside.NodeId), HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await VersionsAsync(w, w.Portatil.Bearer, moved.NodeId), HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await VersionsAsync(w, w.Portatil.Bearer, w.Movil.Root, "?includeTrash=true"), HttpStatusCode.NotFound, "node_not_found");

        var denials = await DenialsAsync(w);
        Assert.Equal(new Guid?[] { outside.NodeId, moved.NodeId, w.Movil.Root }.Order(), denials.Select(d => d.NodeId).Order());
        Assert.All(denials, d => Assert.Equal(("denied", (Guid?)w.Portatil.Id, "backup.restore.versions"), (d.Outcome, d.TargetId, d.Operation)));
    }

    // Escenario: con read pero sin history solo se ve y se descarga la Version actual
    [Fact]
    public async Task With_read_but_no_history_on_a_Space_of_another_user_only_the_current_Version_is_reachable()
    {
        await using var w = await StartAsync();
        var marta = await InScopeAsync(w.Host, sp => sp.GetRequiredService<IStorageQueries>()
            .GetAncestorIdsAsync(w.Ajeno.Root, Ct));
        var owner = (await InScopeAsync(w.Host, sp => sp.GetRequiredService<IStorageQueries>().GetNodeLocationAsync(w.Ajeno.Root, Ct)))!.OwnerUserId;
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name = "De Marta", ownerUserId = owner }, w.Admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var space = (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid();
        Assert.NotEqual(marta[^1], space);
        var grant = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{space}/acl/entries/user/{w.Lucia}",
            new { allow = new[] { "read", "write", "backup.manage" } }, await LoginAsync(w.Host, "marta"));
        Assert.True(grant.IsSuccessStatusCode, await grant.Content.ReadAsStringAsync());
        var job = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = w.Portatil.Id, name = "Trabajo", targetFolderId = space,
            sources = new[] { new { name = "Trabajo", clientPath = "/home/lucia/trabajo" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, w.Pwa);
        Assert.Equal(HttpStatusCode.Created, job.StatusCode);
        var root = (await JsonAsync(await RootsAsync(w, w.Portatil.Bearer))).GetProperty("roots").EnumerateArray()
            .Single(r => r.GetProperty("spaceName").GetString() == "De Marta").GetProperty("nodeId").GetGuid();
        var old = await CommitAsync(w, root, "a.txt", "uno"u8.ToArray(), day: 1);
        var oldUpload = (await InScopeAsync(w.Host, sp => sp.GetRequiredService<IFileVersionRepository>().ListAsync(new NodeId(old.NodeId), Ct)))
            .Single().UploadedAt;
        var current = await CommitAsync(w, root, "a.txt", "dos2"u8.ToArray(), day: 2);
        var bearer = w.Portatil.Bearer;

        var now = Assert.Single(await ItemsAsync(await ListingAsync(w, bearer, root)));
        var past = await ItemsAsync(await ListingAsync(w, bearer, root, at: oldUpload.ToUniversalTime().ToString("O")));
        var versions = (await JsonAsync(await VersionsAsync(w, bearer, old.NodeId))).GetProperty("versions").EnumerateArray()
            .Select(v => v.GetProperty("versionId").GetGuid()).ToList();

        Assert.Equal((current.VersionId, 1), (now.GetProperty("versionId").GetGuid(), now.GetProperty("versionCount").GetInt32()));
        Assert.Empty(past);
        Assert.Equal([current.VersionId], versions);
        Assert.Equal(HttpStatusCode.OK,
            (await RequestAsync(w, HttpMethod.Get, $"/api/backup/device/restore/content/{current.VersionId}", bearer)).StatusCode);
        await AssertCodeAsync(await RequestAsync(w, HttpMethod.Get, $"/api/backup/device/restore/content/{old.VersionId}", bearer),
            HttpStatusCode.NotFound, "version_not_found");
        var denial = Assert.Single(await DenialsAsync(w));
        Assert.Equal(("denied", (Guid?)old.NodeId, (Guid?)w.Portatil.Id, "backup.restore.content"),
            (denial.Outcome, denial.NodeId, denial.TargetId, denial.Operation));
    }

    // Escenario: una Sesion Pwa no puede usar la restauracion del agente
    [Fact]
    public async Task A_Pwa_Session_is_403_device_session_required_on_the_three_routes()
    {
        await using var w = await StartAsync();

        await AssertCodeAsync(await RootsAsync(w, w.Pwa), HttpStatusCode.Forbidden, "device_session_required");
        await AssertCodeAsync(await ListingAsync(w, w.Pwa, w.Portatil.Root), HttpStatusCode.Forbidden, "device_session_required");
        await AssertCodeAsync(await VersionsAsync(w, w.Pwa, w.Portatil.Root), HttpStatusCode.Forbidden, "device_session_required");
    }

    [Fact]
    public async Task The_requests_count_against_the_protocol_limit_and_the_protocol_publishes_the_restore_limits()
    {
        await using var w = await StartAsync(new()
        {
            ["Backup:ProtocolRequestsPerMinute"] = "60", ["Backup:RestoreRequestsPerMinute"] = "120",
            ["Backup:MaxConcurrentRestoreDownloadsPerDevice"] = "2",
        });
        var protocol = await RequestAsync(w, HttpMethod.Get, "/api/backup/protocol", w.Portatil.Bearer);
        var limits = (await JsonAsync(protocol)).GetProperty("limits");
        Assert.Equal((120, 2), (limits.GetProperty("restoreRequestsPerMinute").GetInt32(), limits.GetProperty("maxConcurrentRestoreDownloads").GetInt32()));

        for (var i = 1; i < 60; i++)
            Assert.Equal(HttpStatusCode.OK, (await RootsAsync(w, w.Portatil.Bearer)).StatusCode);
        var limited = await RootsAsync(w, w.Portatil.Bearer);

        await AssertCodeAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.Contains("Retry-After"));
    }
}
