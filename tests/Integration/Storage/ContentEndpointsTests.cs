using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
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
using IdentityUserId = DeviceCloud.Identity.Domain.UserId;
using IdentityTokenScope = DeviceCloud.Identity.Domain.TokenScope;
using UserId = DeviceCloud.Storage.Domain.UserId;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0057: download of content (complete, by range, streaming) and history of Versions with the real Host, PostgreSQL and the file system
/// Blob store (ADR-0017, integration layer). There is no upload by REST in E2: the Versions are created with the ingestion facade.
/// </summary>
public sealed class ContentEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    /// <summary>Keeps the formatted messages of the entries of level Error.</summary>
    private sealed class ErrorLogs : Microsoft.Extensions.Logging.ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Errors { get; } = new();
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Capture(Errors);
        public void Dispose() { }

        private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<string> errors) : Microsoft.Extensions.Logging.ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == Microsoft.Extensions.Logging.LogLevel.Error)
                    errors.Enqueue(formatter(state, exception));
            }
        }
    }

    private async Task<OidcTestHost> StartAsync(Microsoft.Extensions.Logging.ILoggerProvider? logs = null)
    {
        var database = $"content_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, logProvider: logs);
    }

    private sealed record Lucia(string Bearer, Guid Root, Guid User);

    private static async Task<Lucia> LuciaAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return new Lucia(await LoginAsync(host, "lucia"), (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid(), lucia.Value);
    }

    private static CurrentPrincipal AsUser(Guid user) => new(DeviceCloud.Identity.Contracts.PrincipalType.User, user, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    /// <summary>Stores the content and commits it as a Version of <paramref name="name"/> under the root, the way Ingest does.</summary>
    private static async Task<Guid> CommitAsync(OidcTestHost host, Lucia lucia, string name, byte[] content, DateTimeOffset sourceMTime, Guid? deviceId = null, Guid? parent = null)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        Assert.True(await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, default) is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent);
        var result = await ingestion.CommitVersionAsync(AsUser(lucia.User), new CommitVersionRequest(parent ?? lucia.Root, name, hash, content.Length, sourceMTime, deviceId), default);
        return Assert.IsType<CommitVersionResult.Created>(result).NodeId;
    }

    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static async Task<HttpResponseMessage> GetAsync(OidcTestHost host, string bearer, string path, string? range = null, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new("Bearer", bearer);
        if (range is not null)
            request.Headers.TryAddWithoutValidation("Range", range);
        return await host.SecureClient().SendAsync(request, option);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    /// <summary>The entries of <paramref name="action"/> with the <c>action</c> of their caller's details (the permission that was checked).</summary>
    private static async Task<List<string?>> CheckedActionsAsync(OidcTestHost host, string action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("data").TryGetProperty("action", out var a) ? a.GetString() : null).ToList();
    }

    /// <summary>A real Token of "lucia" limited to <paramref name="actions"/> on her root.</summary>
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

    private static async Task<(Guid Current, Guid Previous)> VersionsOfAsync(OidcTestHost host, Guid node)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var all = await scope.ServiceProvider.GetRequiredService<IFileVersionRepository>().ListAsync(new NodeId(node), default);
        return (all.Single(v => v.IsCurrent).Id.Value, all.Single(v => !v.IsCurrent).Id.Value);
    }

    private static readonly DateTimeOffset T09 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T10 = T09.AddHours(1);

    // Escenario: descargar la Versión actual
    [Fact]
    public async Task The_current_Version_is_downloaded_whole_with_ETag_equal_to_its_hash()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var (older, newer) = (Bytes(1000, 1), Bytes(2500, 2));
        var node = await CommitAsync(host, lucia, "a.jpg", older, T09);
        Assert.Equal(node, await CommitAsync(host, lucia, "a.jpg", newer, T10));

        var response = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(newer, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal($"\"{Convert.ToHexStringLower(SHA256.HashData(newer))}\"", response.Headers.ETag!.Tag);
        Assert.Equal(newer.Length, response.Content.Headers.ContentLength);
        Assert.Equal("bytes", Assert.Single(response.Headers.AcceptRanges));
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("a.jpg", response.Content.Headers.ContentDisposition.FileName);
    }

    [Fact]
    public async Task The_thumbnail_endpoint_rejects_an_unknown_size_and_answers_404_with_the_status_while_there_is_none()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "doc.pdf", Bytes(100, 7), T09);

        var invalid = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=xl");
        var none = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=s");

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        var body = await JsonAsync(none);
        Assert.Equal("thumbnail_not_available", body.GetProperty("code").GetString());
        Assert.Contains(body.GetProperty("status").GetString(), new[] { "pending", "unsupported" });
    }

    [Fact]
    public async Task The_file_name_travels_in_UTF8_even_with_non_ASCII_characters_and_quotes()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "Lucía \"final\" 🎉.txt", Bytes(10, 3), T09);

        var response = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var header = string.Join(" ", response.Content.Headers.GetValues("Content-Disposition"));
        Assert.Equal("attachment; filename=\"Luc_a _final_ _.txt\"; filename*=UTF-8''Luc%C3%ADa%20%22final%22%20%F0%9F%8E%89.txt", header);
        Assert.Equal("Lucía \"final\" 🎉.txt", response.Content.Headers.ContentDisposition!.FileNameStar);
    }

    // Escenario: descarga por rango
    [Fact]
    public async Task A_range_of_a_10_MB_file_answers_206_with_exactly_those_bytes()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var content = Bytes(10 * 1024 * 1024, 4);
        var node = await CommitAsync(host, lucia, "grande.bin", content, T09);

        var response = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content", "bytes=1048576-2097151");

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(content.AsSpan(1048576, 1048576).ToArray(), await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(new ContentRangeHeaderValue(1048576, 2097151, content.Length), response.Content.Headers.ContentRange);
        Assert.Equal(1048576, response.Content.Headers.ContentLength);
    }

    [Theory]
    [InlineData("bytes=10485750-", 10, 10485750)]
    [InlineData("bytes=-5", 5, 10485755)]
    [InlineData("bytes=10485000-99999999", 760, 10485000)]
    public async Task Open_ended_suffix_and_oversized_ranges_are_clamped_to_the_size(string range, int length, int offset)
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var content = Bytes(10 * 1024 * 1024, 5);
        var node = await CommitAsync(host, lucia, "grande.bin", content, T09);

        var response = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content", range);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(content.AsSpan(offset, length).ToArray(), await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Several_ranges_are_ignored_and_the_whole_content_is_served()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var content = Bytes(5000, 6);
        var node = await CommitAsync(host, lucia, "a.bin", content, T09);

        var response = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content", "bytes=0-10,20-30");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(content, await response.Content.ReadAsByteArrayAsync());
    }

    // Escenario: rango fuera del tamaño
    [Fact]
    public async Task A_range_past_the_end_of_a_10_MB_file_is_416_range_not_satisfiable()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var content = Bytes(10 * 1024 * 1024, 7);
        var node = await CommitAsync(host, lucia, "grande.bin", content, T09);

        var response = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content", "bytes=20000000-");

        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
        Assert.Equal("range_not_satisfiable", await CodeAsync(response));
        Assert.Equal($"bytes */{content.Length}", string.Join("", response.Content.Headers.GetValues("Content-Range")));
    }

    // Escenario: Versión anterior sin history
    [Fact]
    public async Task A_previous_Version_without_history_is_403_and_audited_while_the_current_one_downloads()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var (older, newer) = (Bytes(100, 8), Bytes(200, 9));
        var node = await CommitAsync(host, lucia, "a.jpg", older, T09);
        await CommitAsync(host, lucia, "a.jpg", newer, T10);
        var (current, previous) = await VersionsOfAsync(host, node);
        var readOnly = await TokenAsync(host, lucia, "read");

        var denied = await GetAsync(host, readOnly, $"/api/nodes/{node}/content?versionId={previous}");
        var currentById = await GetAsync(host, readOnly, $"/api/nodes/{node}/content?versionId={current}");
        var implicitCurrent = await GetAsync(host, readOnly, $"/api/nodes/{node}/content");

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(denied));
        Assert.Equal(newer, await currentById.Content.ReadAsByteArrayAsync());
        Assert.Equal(newer, await implicitCurrent.Content.ReadAsByteArrayAsync());
        Assert.Contains(await AuditAsync(host), a => a is { Action: "storage.access.denied", Outcome: "Denied" });
        Assert.Equal(["history"], await CheckedActionsAsync(host, "storage.access.denied"));
    }

    [Fact]
    public async Task A_Token_with_history_and_without_read_downloads_a_previous_Version_but_not_the_current_one()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var (older, newer) = (Bytes(100, 18), Bytes(200, 19));
        var node = await CommitAsync(host, lucia, "a.jpg", older, T09);
        await CommitAsync(host, lucia, "a.jpg", newer, T10);
        var (_, previous) = await VersionsOfAsync(host, node);
        var historian = await TokenAsync(host, lucia, "history");

        var old = await GetAsync(host, historian, $"/api/nodes/{node}/content?versionId={previous}");
        var current = await GetAsync(host, historian, $"/api/nodes/{node}/content");

        Assert.Equal(older, await old.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, current.StatusCode); // without read the Node is unknown to the caller (Q90)
        Assert.Equal(["read"], await CheckedActionsAsync(host, "storage.access.denied"));
    }

    [Fact]
    public async Task A_superadmin_downloading_a_previous_Version_of_a_foreign_Space_leaves_a_single_audit_entry()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "a.jpg", Bytes(100, 20), T09);
        await CommitAsync(host, lucia, "a.jpg", Bytes(200, 21), T10);
        var (_, previous) = await VersionsOfAsync(host, node);

        var response = await GetAsync(host, await LoginAsync(host, "root"), $"/api/nodes/{node}/content?versionId={previous}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["history"], await CheckedActionsAsync(host, "storage.superadmin.access"));
    }

    // RFC 9110 13.1.5
    [Fact]
    public async Task A_Range_is_honoured_with_the_matching_If_Range_and_ignored_with_a_stale_one()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var content = Bytes(5000, 22);
        var node = await CommitAsync(host, lucia, "a.bin", content, T09);
        var etag = $"\"{Convert.ToHexStringLower(SHA256.HashData(content))}\"";

        async Task<HttpResponseMessage> Get(string ifRange)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"/api/nodes/{node}/content");
            request.Headers.Authorization = new("Bearer", lucia.Bearer);
            request.Headers.TryAddWithoutValidation("Range", "bytes=10-19");
            request.Headers.TryAddWithoutValidation("If-Range", ifRange);
            return await host.SecureClient().SendAsync(request);
        }

        var matching = await Get(etag);
        var stale = await Get("\"0000\"");

        Assert.Equal(HttpStatusCode.PartialContent, matching.StatusCode);
        Assert.Equal(content.AsSpan(10, 10).ToArray(), await matching.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        Assert.Equal(content, await stale.Content.ReadAsByteArrayAsync());
    }

    // storage.md 13.2 (U2): the trash is read-only, not unreadable
    [Fact]
    public async Task A_Node_in_the_trash_can_still_be_downloaded_and_its_history_listed()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var (older, newer) = (Bytes(100, 23), Bytes(200, 24));
        var node = await CommitAsync(host, lucia, "a.jpg", older, T09);
        await CommitAsync(host, lucia, "a.jpg", newer, T10);
        var (_, previous) = await VersionsOfAsync(host, node);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            var space = (await nodes.GetAsync(new NodeId(node), default))!.SpaceId;
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await nodes.LockTreeAsync(space, ct);
                await nodes.LockSubtreeForUpdateAsync(new NodeId(node), ct);
                return await nodes.TrashSubtreeAsync(new NodeId(node), PrincipalRef.ForUser(new UserId(lucia.User)), DateTimeOffset.UtcNow, ct);
            }, CancellationToken.None);
            Assert.Equal(NodeState.Trashed, (await nodes.GetAsync(new NodeId(node), default))!.State);
        }

        var current = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content");
        var old = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content?versionId={previous}");
        var history = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{node}/versions", null, lucia.Bearer);

        Assert.Equal(newer, await current.Content.ReadAsByteArrayAsync());
        Assert.Equal(older, await old.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        Assert.Equal(2, (await JsonAsync(history)).GetArrayLength());
    }

    [Fact]
    public async Task The_owner_downloads_a_previous_Version_and_a_versionId_of_another_Node_is_404()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var (older, newer) = (Bytes(100, 10), Bytes(200, 11));
        var node = await CommitAsync(host, lucia, "a.jpg", older, T09);
        await CommitAsync(host, lucia, "a.jpg", newer, T10);
        var other = await CommitAsync(host, lucia, "b.jpg", Bytes(50, 12), T09);
        var list = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{node}/versions", null, lucia.Bearer));
        var previous = list.EnumerateArray().Single(v => !v.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetGuid();
        var otherVersion = (await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{other}/versions", null, lucia.Bearer))).EnumerateArray().Single().GetProperty("id").GetGuid();

        var old = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content?versionId={previous}");
        var foreign = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content?versionId={otherVersion}");

        Assert.Equal(older, await old.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("version_not_found", await CodeAsync(foreign));
    }

    // Escenario: historial
    [Fact]
    public async Task The_history_lists_the_Versions_of_the_PC_and_the_phone_with_device_size_dates_and_isCurrent()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var (pc, phone) = (Guid.NewGuid(), Guid.NewGuid());
        var node = await CommitAsync(host, lucia, "doc.txt", Bytes(100, 13), T09, pc);
        await CommitAsync(host, lucia, "doc.txt", Bytes(300, 14), T10, phone);

        var response = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{node}/versions", null, lucia.Bearer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await JsonAsync(response)).EnumerateArray().ToList();
        Assert.Equal([phone, pc], items.Select(i => i.GetProperty("deviceId").GetGuid()));
        Assert.Equal([300L, 100L], items.Select(i => i.GetProperty("size").GetInt64()));
        Assert.Equal([true, false], items.Select(i => i.GetProperty("isCurrent").GetBoolean()));
        Assert.Equal([T10, T09], items.Select(i => i.GetProperty("sourceMTime").GetDateTimeOffset()));
        Assert.All(items, i =>
        {
            Assert.True(i.GetProperty("uploadedAt").GetDateTimeOffset() > T10);
            Assert.Equal(JsonValueKind.Null, i.GetProperty("restoredFromVersionId").ValueKind);
            Assert.Equal("user", i.GetProperty("uploadedBy").GetProperty("type").GetString());
            Assert.Equal(lucia.User, i.GetProperty("uploadedBy").GetProperty("userId").GetGuid());
        });
    }

    // Escenario: historial denegado
    [Fact]
    public async Task A_user_without_relation_to_the_Space_cannot_list_the_history_or_download()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "doc.txt", Bytes(100, 15), T09);
        await SeedUserAsync(host, "pablo", IdentityRole.User);
        var pablo = await LoginAsync(host, "pablo");

        var list = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{node}/versions", null, pablo);
        var download = await GetAsync(host, pablo, $"/api/nodes/{node}/content");

        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound], [list.StatusCode, download.StatusCode]);
        Assert.Equal("node_not_found", await CodeAsync(list));
        // Repeated denials of the same principal, node and source are aggregated into one entry (0089).
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var denials = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == "storage.access.denied").ToListAsync();
        Assert.Equal(2, denials.Sum(e => e.RepeatCount));
    }

    // Escenario: carpeta
    [Fact]
    public async Task A_folder_is_400_not_a_file()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);

        var content = await GetAsync(host, lucia.Bearer, $"/api/nodes/{lucia.Root}/content");
        var versions = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{lucia.Root}/versions", null, lucia.Bearer);

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], [content.StatusCode, versions.StatusCode]);
        Assert.Equal(["not_a_file", "not_a_file"], [await CodeAsync(content), await CodeAsync(versions)]);
    }

    [Fact]
    public async Task An_unknown_Node_is_404_node_not_found()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);

        var response = await GetAsync(host, lucia.Bearer, $"/api/nodes/{Guid.NewGuid()}/content");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("node_not_found", await CodeAsync(response));
    }

    // Escenario: Blob ausente del motor
    [Fact]
    public async Task A_Blob_deleted_from_the_engine_is_500_blob_missing_logged_and_audited_without_details_for_the_client()
    {
        var logs = new ErrorLogs();
        await using var host = await StartAsync(logs);
        var lucia = await LuciaAsync(host);
        var content = Bytes(1000, 16);
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var node = await CommitAsync(host, lucia, "a.jpg", content, T09);
        await host.Factory.Services.GetRequiredService<IBlobStore>().DeleteAsync(new BlobHash(hash), default);

        var response = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("blob_missing", JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain(hash, body);
        Assert.Contains(await AuditAsync(host), a => a is { Action: "storage.gc.blob_missing", Outcome: "Failed" });
        Assert.Contains(logs.Errors, m => m.Contains("missing from the engine") && m.Contains(hash));
    }

    // Prueba de integración: ficheros de varios cientos de MB sin crecimiento de memoria
    [Fact]
    public async Task A_256_MB_file_streams_with_a_memory_growth_far_below_its_size()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        const long size = 256L * 1024 * 1024;
        var chunk = Bytes(1024 * 1024, 17);
        Stream Source() => new RepeatingStream(chunk, size);
        string hash;
        await using (var hashing = Source())
            hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(hashing));
        Guid node;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
            await using (var upload = Source())
                Assert.Equal(BlobStoreResult.Stored, await ingestion.StoreBlobAsync(hash, upload, size, default));
            node = Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(AsUser(lucia.User), new CommitVersionRequest(lucia.Root, "enorme.bin", hash, size, T09, null), default)).NodeId;
        }

        GC.Collect();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        long peak = before;
        using var response = await GetAsync(host, lucia.Bearer, $"/api/nodes/{node}/content", option: HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var body = await response.Content.ReadAsStreamAsync())
        {
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await body.ReadAsync(buffer)) > 0)
            {
                sha.AppendData(buffer, 0, n);
                read += n;
                if ((read & 0x1FFFFFF) < buffer.Length) // every 32 MB, after a full collection: only live memory counts, not garbage
                    peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true));
            }
            Assert.Equal(size, read);
        }

        Assert.Equal(hash, Convert.ToHexStringLower(sha.GetHashAndReset()));
        Assert.True(peak - before < size / 4, $"The managed memory grew {(peak - before) / (1024 * 1024)} MB while a {size / (1024 * 1024)} MB file was downloaded.");
    }

    /// <summary>A read-only stream of <c>length</c> bytes made of <c>chunk</c> repeated, so a test can produce a huge file without holding it.</summary>
    private sealed class RepeatingStream(byte[] chunk, long length) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = (int)Math.Min(buffer.Length, length - _position);
            for (var done = 0; done < count;)
            {
                var from = (int)(_position % chunk.Length);
                var take = Math.Min(count - done, chunk.Length - from);
                chunk.AsSpan(from, take).CopyTo(buffer[done..]);
                done += take;
                _position += take;
            }
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
    }

    // ---- Issue 0066: GET /api/nodes/{id}/thumbnail ----

    private static byte[] SampleJpeg(SkiaSharp.SKColor? color = null)
    {
        using var bitmap = new SkiaSharp.SKBitmap(800, 600);
        bitmap.Erase(color ?? SkiaSharp.SKColors.SteelBlue);
        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    /// <summary>Runs the thumbnail worker by hand until it has nothing left (the hosted one may race with it; the claim keeps them apart).</summary>
    private static async Task DrainThumbnailsAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var process = scope.ServiceProvider.GetRequiredService<ProcessThumbnails>();
        for (var i = 0; i < 20 && await process.RunOnceAsync(CancellationToken.None) != ThumbnailRunOutcome.Idle; i++)
        {
        }
    }

    /// <summary>Commits a JPEG and generates its thumbnails; returns the Node and the hash of the M WebP.</summary>
    private static async Task<(Guid Node, string Webp)> NodeWithThumbnailAsync(OidcTestHost host, Lucia lucia)
    {
        var content = SampleJpeg();
        var node = await CommitAsync(host, lucia, "photo.jpg", content, T09);
        await DrainThumbnailsAsync(host);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var thumbnail = await scope.ServiceProvider.GetRequiredService<IThumbnailRepository>().GetAsync(new BlobHash(Convert.ToHexStringLower(SHA256.HashData(content))), ThumbnailSize.M, default);
        return (node, Assert.IsType<Thumbnail>(thumbnail).ThumbBlob.Value);
    }

    private static async Task<HttpResponseMessage> GetThumbnailAsync(OidcTestHost host, string bearer, string path, string? ifNoneMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new("Bearer", bearer);
        if (ifNoneMatch is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await host.SecureClient().SendAsync(request);
    }

    [Fact]
    public async Task The_thumbnail_is_a_200_webp_with_ETag_nosniff_and_private_no_cache_and_a_matching_ETag_is_304_with_the_same_headers()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var (node, webp) = await NodeWithThumbnailAsync(host, lucia);
        var etag = $"\"{webp}\"";

        var ok = await GetThumbnailAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=m");
        var exact = await GetThumbnailAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=m", etag);
        var inList = await GetThumbnailAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=m", $"\"other\", {etag}");
        var weak = await GetThumbnailAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=m", $"W/{etag}");
        var star = await GetThumbnailAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=m", "*");
        var different = await GetThumbnailAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=m", "\"other\"");

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("image/webp", ok.Content.Headers.ContentType!.MediaType);
        Assert.Equal(etag, ok.Headers.ETag!.Tag);
        Assert.Equal("nosniff", Assert.Single(ok.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-cache, private", string.Join(", ", ok.Headers.CacheControl!.ToString().Split(", ").Order()));
        var body = await ok.Content.ReadAsByteArrayAsync();
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(body, 0, 4));
        Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(body, 8, 4));
        Assert.Equal(webp, Convert.ToHexStringLower(SHA256.HashData(body)));
        foreach (var notModified in new[] { exact, inList, weak, star })
        {
            Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
            Assert.Equal(etag, notModified.Headers.ETag!.Tag);
            Assert.Equal("no-cache, private", string.Join(", ", notModified.Headers.CacheControl!.ToString().Split(", ").Order()));
        }
        Assert.Equal(HttpStatusCode.OK, different.StatusCode);
    }

    [Fact]
    public async Task A_304_does_not_open_the_object_in_the_engine_but_a_200_answers_500_blob_missing_when_the_WebP_is_gone()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var (node, webp) = await NodeWithThumbnailAsync(host, lucia);
        await host.Factory.Services.GetRequiredService<IBlobStore>().DeleteAsync(new BlobHash(webp), default);

        var cached = await GetThumbnailAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=m", $"\"{webp}\"");
        var missing = await GetThumbnailAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size=m");

        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, missing.StatusCode);
        var body = await missing.Content.ReadAsStringAsync();
        Assert.Equal("blob_missing", JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain(webp, body);
    }

    [Fact]
    public async Task A_Token_without_read_gets_404_and_a_previous_Version_needs_history_for_its_thumbnail()
    {
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var node = await CommitAsync(host, lucia, "photo.jpg", SampleJpeg(), T09);
        await CommitAsync(host, lucia, "photo.jpg", SampleJpeg(SkiaSharp.SKColors.Orange), T10);
        await DrainThumbnailsAsync(host);
        var (current, previous) = await VersionsOfAsync(host, node);
        var readOnly = await TokenAsync(host, lucia, "read");
        var historian = await TokenAsync(host, lucia, "history");

        var withoutRead = await GetThumbnailAsync(host, historian, $"/api/nodes/{node}/thumbnail");
        var olderWithoutHistory = await GetThumbnailAsync(host, readOnly, $"/api/nodes/{node}/thumbnail?versionId={previous}");
        var currentById = await GetThumbnailAsync(host, readOnly, $"/api/nodes/{node}/thumbnail?versionId={current}");
        var olderWithHistory = await GetThumbnailAsync(host, historian, $"/api/nodes/{node}/thumbnail?versionId={previous}");

        Assert.Equal(HttpStatusCode.NotFound, withoutRead.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, olderWithoutHistory.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(olderWithoutHistory));
        Assert.Equal(HttpStatusCode.OK, currentById.StatusCode);
        Assert.Equal(HttpStatusCode.OK, olderWithHistory.StatusCode);
    }

    /// <summary>
    /// The real iPhone photos of issue 0066 (the development environment cannot encode HEIC, so there is no sample to commit). It does nothing unless
    /// <c>HEIC_SAMPLES_DIR</c> names a directory with .heic or .heif files; see docs/modules/storage.md 18.1.
    /// </summary>
    [HeicSamplesFact]
    public async Task Real_HEIC_photos_get_both_thumbnails_through_the_real_Host_and_are_written_for_a_visual_check()
    {
        var samples = Environment.GetEnvironmentVariable("HEIC_SAMPLES_DIR")!;
        var output = Environment.GetEnvironmentVariable("HEIC_OUT_DIR") is { Length: > 0 } o ? o : Path.Combine(samples, "out");
        Directory.CreateDirectory(output);
        var files = Directory.EnumerateFiles(samples).Where(f => f.EndsWith(".heic", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".heif", StringComparison.OrdinalIgnoreCase)).Order().ToList();
        await using var host = await StartAsync();
        var lucia = await LuciaAsync(host);
        var problems = new List<string>();

        foreach (var file in files)
        {
            var content = await File.ReadAllBytesAsync(file);
            var name = Path.GetFileName(file);
            var node = await CommitAsync(host, lucia, name, content, T09);
            await DrainThumbnailsAsync(host);
            await using var scope = host.Factory.Services.CreateAsyncScope();
            var task = await scope.ServiceProvider.GetRequiredService<IThumbnailRepository>().GetTaskAsync(new BlobHash(Convert.ToHexStringLower(SHA256.HashData(content))), default);
            foreach (var size in new[] { "m", "s" })
            {
                var response = await GetThumbnailAsync(host, lucia.Bearer, $"/api/nodes/{node}/thumbnail?size={size}");
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    problems.Add($"{name} size={size}: HTTP {(int)response.StatusCode}; task status={task?.Status}, attempts={task?.Attempts}, lastError={task?.LastError}");
                    continue;
                }
                var webp = await response.Content.ReadAsByteArrayAsync();
                await File.WriteAllBytesAsync(Path.Combine(output, $"{Path.GetFileNameWithoutExtension(name)}.{size}.webp"), webp);
                using var decoded = SkiaSharp.SKBitmap.Decode(webp);
                var expected = size == "m" ? 1024 : 256;
                // A photo smaller than the side is not enlarged, so the side is a ceiling; a camera photo reaches it.
                if (decoded is null || Math.Max(decoded.Width, decoded.Height) is var longest && (longest > expected || longest < expected / 2))
                    problems.Add($"{name} size={size}: expected the longest side to be about {expected}, got {decoded?.Width}x{decoded?.Height}");
            }
        }

        Assert.True(problems.Count == 0, "Problems with the HEIC photos:\n" + string.Join("\n", problems));
    }
}

/// <summary>xunit 2 has no dynamic skip: skipped, with the reason, unless <c>HEIC_SAMPLES_DIR</c> names a directory with real HEIC photos.</summary>
public sealed class HeicSamplesFactAttribute : FactAttribute
{
    public HeicSamplesFactAttribute()
    {
        var dir = Environment.GetEnvironmentVariable("HEIC_SAMPLES_DIR");
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            Skip = "Set HEIC_SAMPLES_DIR to a directory with .heic photos to try the real decoder (docs/modules/storage.md 18.1).";
    }
}
