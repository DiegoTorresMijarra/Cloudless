using System.Net;
using System.Text.Json;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>Interactive uploads received over tus with a Pwa bearer and finalized (ingest.md 12.4 and 12.5, issue 0147).</summary>
public class InteractiveTusTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const long MiB = 1L << 20;
    private const long GiB = 1L << 30;

    internal sealed record Target(string Bearer, string UploadId, TusGeneratedData Data);

    internal static async Task<Target> RegisterAsync(TusWorld w, long size, string name = "a.pdf", Guid? parent = null, string? bearer = null,
        string policy = "AddVersion", string mtime = "2026-02-01T10:00:00Z", string? sha256 = null, int seed = 7)
    {
        bearer ??= w.LuciaPwa;
        var item = new { clientKey = "1", relativePath = name, size, mtime, namePolicy = policy, sha256 };
        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/uploads/interactive",
            new { parentNodeId = parent ?? w.PersonalRoot, items = new[] { item } }, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await JsonAsync(response)).GetProperty("items")[0].GetProperty("uploadId").GetString()!;
        return new Target(bearer, id, new TusGeneratedData(size, seed));
    }

    internal static Dictionary<string, string> Only(string uploadId) => new() { ["uploadId"] = uploadId };

    internal static TusTestClient Pwa(TusWorld w, string bearer) => w.Client(bearer, protocol: null);

    internal static async Task<(TusTestClient Client, Uri Location)> CreateAsync(TusWorld w, Target t)
    {
        var client = Pwa(w, t.Bearer);
        using var response = await client.CreateAsync("/uploads", t.Data.Size, Only(t.UploadId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (client, new Uri(client.Http.BaseAddress!, response.Headers.Location!));
    }

    internal static async Task<HttpResponseMessage> PatchRestAsync(TusTestClient client, Uri location, Target t, long offset = 0) =>
        await client.PatchAsync(location, offset, t.Data.OpenAt(offset));

    internal static async Task<JsonElement> StatusAsync(TusWorld w, Target t)
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, $"/api/uploads/{t.UploadId}", null, t.Bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    internal static async Task<JsonElement> UploadAsync(TusWorld w, Target t)
    {
        var (client, location) = await CreateAsync(w, t);
        using var patched = await PatchRestAsync(client, location, t);
        Assert.Equal(HttpStatusCode.NoContent, patched.StatusCode);
        return await StatusAsync(w, t);
    }

    internal static string? Text(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static bool? Flag(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    internal static void AssertCommitted(JsonElement status, string finalName)
    {
        Assert.Equal(("committed", (string?)finalName, (bool?)true), (Text(status, "state"), Text(status, "finalName"), Flag(status, "isCurrent")));
        Assert.NotNull(Text(status, "versionId"));
    }

    internal static async Task<long> VersionsAsync(TusWorld w, string where = "true") => Convert.ToInt64(await w.ScalarAsync(
        $"SELECT count(*) FROM storage.file_versions v JOIN storage.nodes n ON n.\"Id\" = v.\"NodeId\" WHERE {where}"));

    internal static async Task<Guid> FolderAsync(TusWorld w, Guid parent, string name)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, w.LuciaPwa);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    internal static async Task<(Guid Id, string Token)> PabloAsync(TusWorld w)
    {
        var pablo = (await SeedUserAsync(w.Host, "pablo", IdentityRole.User)).Value;
        return (pablo, await w.Host.MintAsync("pwa", userId: pablo));
    }

    internal static async Task AclAsync(TusWorld w, Guid node, Guid user, string[] allow, string[] deny)
    {
        var response = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{user}", new { allow, deny }, w.LuciaPwa);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    internal static async Task AssertDeniedAsync(TusWorld w, Target t)
    {
        var status = await StatusAsync(w, t);
        Assert.Equal(("failed", "denied"), (Text(status, "state"), status.GetProperty("error").GetProperty("code").GetString()));
        Assert.Empty(Directory.Exists(w.StagingRoot) ? Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task A_complete_upload_without_a_client_hash_commits_a_Version_with_the_recalculated_hash()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var t = await RegisterAsync(w, 3 * MiB);
        var (client, location) = await CreateAsync(w, t);

        using var first = await client.PatchAsync(location, 0, t.Data.OpenAt(0).Limit(MiB));
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        using var second = await PatchRestAsync(client, location, t, MiB);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);

        AssertCommitted(await StatusAsync(w, t), "a.pdf");
        Assert.Equal(1, await VersionsAsync(w, $"v.\"BlobHash\" = '{t.Data.Sha256Hex()}'"));
        var committed = Assert.IsType<DeviceCloud.Ingest.Contracts.UploadCommitted>(Assert.Single(w.Events.Published));
        Assert.Equal(DeviceCloud.Ingest.Contracts.IngestUploadKind.Interactive, committed.Kind);
    }

    [Fact]
    public async Task An_interrupted_upload_resumes_from_the_offset_of_HEAD()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var t = await RegisterAsync(w, MiB);
        var (client, location) = await CreateAsync(w, t);
        using var first = await client.PatchAsync(location, 0, t.Data.OpenAt(0).Limit(300_000));
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);

        var offset = await client.OffsetAsync(location);
        Assert.Equal(300_000, offset);
        using var rest = await PatchRestAsync(client, location, t, offset!.Value);

        AssertCommitted(await StatusAsync(w, t), "a.pdf");
        Assert.Equal(1, await VersionsAsync(w, $"v.\"BlobHash\" = '{t.Data.Sha256Hex()}'"));
    }

    [Fact]
    public async Task CreateWithSuffix_reports_the_final_name()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        AssertCommitted(await UploadAsync(w, await RegisterAsync(w, 1000, "informe.pdf")), "informe.pdf");

        var status = await UploadAsync(w, await RegisterAsync(w, 2000, "informe.pdf", policy: "CreateWithSuffix"));

        AssertCommitted(status, "informe (1).pdf");
    }

    [Fact]
    public async Task An_older_file_becomes_current_with_the_commit_time_as_its_source_mtime()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        await UploadAsync(w, await RegisterAsync(w, 1000, "foto.jpg", mtime: "2024-05-01T00:00:00Z"));

        var status = await UploadAsync(w, await RegisterAsync(w, 2000, "foto.jpg", mtime: "2023-01-01T00:00:00Z"));

        AssertCommitted(status, "foto.jpg");
        Assert.Equal(1, await VersionsAsync(w, "v.\"SupersededAt\" > now() - interval '5 minutes' AND v.\"SourceMTime\" = timestamptz '2024-05-01T00:00:00Z'"));
        Assert.Equal(1, await VersionsAsync(w, "v.\"SupersededAt\" IS NULL AND v.\"SourceMTime\" > now() - interval '5 minutes'"));
    }

    [Fact]
    public async Task Finalizing_again_does_not_create_another_Version()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var t = await RegisterAsync(w, 1000);
        await UploadAsync(w, t);

        var again = await SendAsync(w.Host, HttpMethod.Post, $"/api/uploads/{t.UploadId}/finalize", null, t.Bearer);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        AssertCommitted(await StatusAsync(w, t), "a.pdf");
        Assert.Equal(1, await VersionsAsync(w));
    }

    [Fact]
    public async Task A_client_hash_that_differs_answers_460_and_deletes_the_staging_file()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var t = await RegisterAsync(w, 1000, sha256: "sha256:" + new string('a', 64));
        var (client, location) = await CreateAsync(w, t);

        using var response = await PatchRestAsync(client, location, t);

        await TusWorld.AssertProblemAsync(response, (HttpStatusCode)460, "hash_mismatch");
        Assert.Empty(Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("size", "2")]
    [InlineData("mtime", "2020-01-01T00:00:00.000Z")]
    [InlineData("sha256", "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")]
    public async Task Optional_metadata_is_compared_when_present(string key, string value)
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var t = await RegisterAsync(w, 1000, sha256: "sha256:" + new TusGeneratedData(1000).Sha256Hex());
        var client = Pwa(w, t.Bearer);

        using var response = await client.CreateAsync("/uploads", 1000, new Dictionary<string, string> { ["uploadId"] = t.UploadId, [key] = value });

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.BadRequest, "upload_metadata_mismatch");
    }

    [Fact]
    public async Task The_staging_limit_is_per_user()
    {
        await using var w = await TusWorld.StartAsync(fixture, new() { ["Ingest:MaxStagedBytesPerUser"] = GiB.ToString(), ["Ingest:MaxFileBytes"] = GiB.ToString() }, freeBytes: 100 * GiB);
        var open = await RegisterAsync(w, 900 * MiB, "big.bin");
        await CreateAsync(w, open);
        var next = await RegisterAsync(w, 200 * MiB, "more.bin");

        using var response = await Pwa(w, next.Bearer).CreateAsync("/uploads", next.Data.Size, Only(next.UploadId));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.TooManyRequests, "user_staging_limit");
    }

    [Fact]
    public async Task The_open_uploads_limit_is_per_user()
    {
        await using var w = await TusWorld.StartAsync(fixture, new() { ["Ingest:MaxOpenUploadsPerUser"] = "1" });
        await CreateAsync(w, await RegisterAsync(w, 1000, "one.bin"));
        var next = await RegisterAsync(w, 1000, "two.bin");

        using var response = await Pwa(w, next.Bearer).CreateAsync("/uploads", 1000, Only(next.UploadId));

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.TooManyRequests, "too_many_open_uploads");
    }

    [Fact]
    public async Task The_requests_of_a_user_are_limited_except_PATCH()
    {
        await using var w = await TusWorld.StartAsync(fixture, new() { ["Ingest:InteractiveTusRequestsPerMinute"] = "60" });
        var t = await RegisterAsync(w, 1000);
        var (client, location) = await CreateAsync(w, t);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 60; i++)
        {
            using var head = await client.HeadAsync(location);
            statuses.Add(head.StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
        using var patch = await PatchRestAsync(client, location, t);
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
    }

    [Fact]
    public async Task Another_users_upload_and_a_backup_upload_are_not_found_for_a_Pwa_session()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var mine = await RegisterAsync(w, 1000);
        var backup = await w.RegisterAsync(w.Movil, 1000);
        var (_, pablo) = await PabloAsync(w);

        using var foreign = await Pwa(w, pablo).CreateAsync("/uploads", 1000, Only(mine.UploadId));
        using var otherKind = await Pwa(w, w.LuciaPwa).CreateAsync("/uploads", 1000, Only(backup.UploadId));

        await TusWorld.AssertProblemAsync(foreign, HttpStatusCode.NotFound, "upload_not_found");
        await TusWorld.AssertProblemAsync(otherKind, HttpStatusCode.NotFound, "upload_not_found");
        Assert.Equal(2, (await w.AuditAsync()).Count(e => e.Action == "ingest.access.denied"));
    }

    [Fact]
    public async Task A_Device_session_does_not_find_an_interactive_upload()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var t = await RegisterAsync(w, 1000);

        using var response = await w.Client(w.MovilToken).CreateAsync("/uploads", 1000, new Dictionary<string, string>
        {
            ["uploadId"] = t.UploadId, ["runId"] = Guid.NewGuid().ToString(), ["nodePath"] = "/a.pdf",
            ["sha256"] = "sha256:" + t.Data.Sha256Hex(), ["size"] = "1000", ["mtime"] = "2026-02-01T10:00:00.000Z",
        });

        await TusWorld.AssertProblemAsync(response, HttpStatusCode.NotFound, "upload_not_found");
    }

    [Fact]
    public async Task A_new_Version_of_a_file_with_deny_write_fails_as_denied()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var docs = await FolderAsync(w, w.PersonalRoot, "Docs");
        await UploadAsync(w, await RegisterAsync(w, 1000, "a.txt", parent: docs));
        var file = (Guid)(await w.ScalarAsync($"SELECT \"Id\" FROM storage.nodes WHERE \"ParentId\" = '{docs}'"))!;
        var (pablo, token) = await PabloAsync(w);
        await AclAsync(w, docs, pablo, ["read", "write"], []);
        await AclAsync(w, file, pablo, ["read"], ["write"]);
        var t = await RegisterAsync(w, 2000, "a.txt", parent: docs, bearer: token);
        var (client, location) = await CreateAsync(w, t);

        using var patched = await PatchRestAsync(client, location, t);

        await AssertDeniedAsync(w, t);
        Assert.Equal(1, await VersionsAsync(w));
    }

    [Fact]
    public async Task A_write_revoked_before_the_last_PATCH_fails_as_denied()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var docs = await FolderAsync(w, w.PersonalRoot, "Docs");
        var (pablo, token) = await PabloAsync(w);
        await AclAsync(w, docs, pablo, ["read", "write"], []);
        var t = await RegisterAsync(w, 2000, "b.txt", parent: docs, bearer: token);
        var (client, location) = await CreateAsync(w, t);
        await AclAsync(w, docs, pablo, ["read"], []);

        using var patched = await PatchRestAsync(client, location, t);

        await AssertDeniedAsync(w, t);
        Assert.Equal(0, await VersionsAsync(w));
    }
}

/// <summary>The contract of tus (0115) again, against an interactive upload received with a Pwa bearer (0147).</summary>
public sealed class DeviceCloudInteractiveTusServerContractTests(IdentityDatabaseFixture fixture) : DeviceCloud.Contract.Tests.Tus.TusServerContract, IClassFixture<IdentityDatabaseFixture>
{
    private TusWorld? _world;
    private int _files;

    protected override string CollectionPath => "/uploads";

    protected override async Task<TusTestClient> StartAsync()
    {
        _world = await TusWorld.StartAsync(fixture);
        return _world.Client(_world.LuciaPwa, protocol: null);
    }

    protected override async Task<(Uri Location, TusGeneratedData Data)> CreateResourceAsync(long size)
    {
        var target = await InteractiveTusTests.RegisterAsync(_world!, size, $"contract-{_files++}.bin");
        using var response = await Client.CreateAsync(CollectionPath, size, new Dictionary<string, string> { ["uploadId"] = target.UploadId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (new Uri(Client.Http.BaseAddress!, response.Headers.Location!), target.Data);
    }

    protected override async Task StopAsync()
    {
        if (_world is not null) await _world.DisposeAsync();
    }
}
