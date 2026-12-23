using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Ingest.Infrastructure;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Integration.Tests.Ingest.Tus;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Ingest;

/// <summary>Registration and cancellation of interactive uploads over PostgreSQL (ingest.md 12.3 and 12.7, issue 0146).</summary>
public class InteractiveRegistrationTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const long GiB = 1L << 30;

    private static object Item(string key, string path, long size) =>
        new { clientKey = key, relativePath = path, size, mtime = "2026-02-01T10:00:00Z", namePolicy = "AddVersion" };

    private static Task<HttpResponseMessage> Register(TusWorld w, string bearer, Guid parent, params object[] items) =>
        SendAsync(w.Host, HttpMethod.Post, "/api/uploads/interactive", new { parentNodeId = parent, items }, bearer);

    /// <summary>A Device session states its protocol version on every API call (backup.md), or it gets 426 before anything else.</summary>
    private static async Task<HttpResponseMessage> SendAsDevice(TusWorld w, HttpMethod method, string path, object? body)
    {
        using var client = w.Host.Factory.CreateClient();
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", w.MovilToken);
        request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        return await client.SendAsync(request);
    }

    private static async Task<(Guid Batch, List<(string Key, string? Id, string? Code)> Items)> Created(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        return (body.GetProperty("batchId").GetGuid(), [.. body.GetProperty("items").EnumerateArray().Select(i => (
            i.GetProperty("clientKey").GetString()!,
            i.TryGetProperty("uploadId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null,
            i.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? e.GetProperty("code").GetString() : null))]);
    }

    private static async Task<long> CountAsync(TusWorld w, string where = "true") =>
        Convert.ToInt64(await w.ScalarAsync($"SELECT count(*) FROM ingest.uploads WHERE {where}"));

    private static async Task<List<string>> ActionsAsync(TusWorld w) => (await w.AuditAsync()).Select(e => e.Action).ToList();

    [Fact]
    public async Task A_batch_is_registered_Ready_without_device_or_reservation()
    {
        await using var w = await TusWorld.StartAsync(fixture);

        var (batch, items) = await Created(await Register(w, w.LuciaPwa, w.PersonalRoot,
            Item("1", "a.pdf", 1_000_000), Item("2", "img/b.jpg", 2_000_000)));

        Assert.All(items, i => Assert.NotNull(i.Id));
        Assert.Equal(2, await CountAsync(w,
            $"\"CorrelationId\" = '{batch}' AND \"Kind\" = 'Interactive' AND \"State\" = 'Ready' AND \"DeviceId\" IS NULL AND \"QuotaReservationId\" IS NULL"));
        Assert.Equal("img/b.jpg", await w.ScalarAsync($"SELECT \"NodePath\" FROM ingest.uploads WHERE \"Id\" = '{items[1].Id}'"));
    }

    [Fact]
    public async Task Element_errors_do_not_reject_the_batch()
    {
        await using var w = await TusWorld.StartAsync(fixture);

        var (_, items) = await Created(await Register(w, w.LuciaPwa, w.PersonalRoot,
            Item("1", "a.pdf", 1), Item("2", "x/../y.txt", 1), Item("3", "a.pdf", 1), Item("4", "b.pdf", 1)));

        Assert.Equal([null, "invalid_path", "duplicate_entry", null], items.Select(i => i.Code));
        Assert.Equal(2, await CountAsync(w));
    }

    [Fact]
    public async Task The_quota_pre_check_counts_the_backup_reservations()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        await w.ScalarAsync($"UPDATE storage.spaces SET \"QuotaBytes\" = {10 * GiB} WHERE \"Id\" = '{w.PersonalSpace}'");
        var reserved = await w.RegisterAsync(w.Movil, 100);
        await w.ScalarAsync($"UPDATE storage.usage_counters SET \"UsedBytes\" = {7 * GiB}, \"ReservedBytes\" = {5 * GiB / 2} WHERE \"ScopeId\" = '{w.PersonalSpace}'");

        var response = await Register(w, w.LuciaPwa, w.PersonalRoot, Item("1", "a.bin", GiB));

        Assert.Equal((HttpStatusCode)507, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("quota_exceeded", body.GetProperty("code").GetString());
        var missing = Assert.Single(body.GetProperty("scopes").EnumerateArray());
        Assert.Equal("space", missing.GetProperty("scope").GetString());
        Assert.Equal(GiB / 2, missing.GetProperty("missingBytes").GetInt64());
        Assert.Equal(1, await CountAsync(w)); // only the backup upload of reserved
        Assert.NotNull(reserved);
    }

    [Fact]
    public async Task A_superadmin_registers_in_the_space_of_another_user_and_it_is_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var root = await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);
        var bearer = await w.Host.MintAsync("pwa", userId: root.Value, role: "superadmin");

        await Created(await Register(w, bearer, w.PersonalRoot, Item("1", "a.pdf", 1)));

        Assert.Equal(1, await CountAsync(w, $"\"UserId\" = '{root.Value}'"));
        Assert.Contains("storage.superadmin.access", await ActionsAsync(w));
    }

    [Fact]
    public async Task A_reader_is_denied_and_a_stranger_does_not_learn_the_folder_exists()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var pablo = await SeedUserAsync(w.Host, "pablo", IdentityRole.User);
        var bearer = await w.Host.MintAsync("pwa", userId: pablo.Value);

        await TusWorld.AssertProblemAsync(await Register(w, bearer, w.PersonalRoot, Item("1", "a.pdf", 1)), HttpStatusCode.NotFound, "node_not_found");

        var grant = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{w.PersonalRoot}/acl/entries/user/{pablo.Value}",
            new { allow = new[] { "read" }, deny = Array.Empty<string>() }, w.LuciaPwa);
        Assert.True(grant.IsSuccessStatusCode, await grant.Content.ReadAsStringAsync());

        await TusWorld.AssertProblemAsync(await Register(w, bearer, w.PersonalRoot, Item("1", "a.pdf", 1)), HttpStatusCode.Forbidden, "node_action_denied");
        Assert.Contains("storage.access.denied", await ActionsAsync(w));
        Assert.Equal(0, await CountAsync(w));
    }

    [Fact]
    public async Task Only_a_Pwa_session_registers()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var client = await w.Host.MintAsync("oauth_client", userId: w.Lucia);

        await TusWorld.AssertProblemAsync(await Register(w, client, w.PersonalRoot, Item("1", "a", 1)), HttpStatusCode.Forbidden, "interactive_session_required");
        await TusWorld.AssertProblemAsync(await SendAsDevice(w, HttpMethod.Post, "/api/uploads/interactive", new { parentNodeId = w.PersonalRoot, items = new[] { Item("1", "a", 1) } }), HttpStatusCode.Forbidden, "session_kind_not_allowed");
        Assert.Equal(0, await CountAsync(w));
    }

    [Fact]
    public async Task The_request_errors_have_their_status_and_code()
    {
        await using var w = await TusWorld.StartAsync(fixture, new() { ["Ingest:InteractiveBatchMaxItems"] = "10", ["Ingest:MaxRegisteredUploadsPerUser"] = "100" });

        await TusWorld.AssertProblemAsync(await Register(w, w.LuciaPwa, w.PersonalRoot), HttpStatusCode.BadRequest, "invalid_batch");
        await TusWorld.AssertProblemAsync(
            await Register(w, w.LuciaPwa, w.PersonalRoot, [.. Enumerable.Range(0, 11).Select(i => Item($"{i}", $"{i}.a", 1))]),
            HttpStatusCode.RequestEntityTooLarge, "batch_too_large");
        await TusWorld.AssertProblemAsync(await Register(w, w.LuciaPwa, Guid.NewGuid(), Item("1", "a", 1)), HttpStatusCode.NotFound, "node_not_found");

        for (var round = 0; round < 10; round++)
            await Created(await Register(w, w.LuciaPwa, w.PersonalRoot, [.. Enumerable.Range(0, 10).Select(i => Item($"{i}", $"{round}-{i}", 1))]));
        await TusWorld.AssertProblemAsync(await Register(w, w.LuciaPwa, w.PersonalRoot, Item("1", "a", 1)), HttpStatusCode.TooManyRequests, "too_many_registered_uploads");
    }

    [Fact]
    public async Task Cancelling_an_upload_or_a_batch_is_idempotent_and_private()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var (batch, items) = await Created(await Register(w, w.LuciaPwa, w.PersonalRoot, Item("1", "a", 1), Item("2", "b", 1)));
        var pablo = await SeedUserAsync(w.Host, "pablo", IdentityRole.User);
        var stranger = await w.Host.MintAsync("pwa", userId: pablo.Value);

        await TusWorld.AssertProblemAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/uploads/{items[0].Id}/cancel", null, stranger), HttpStatusCode.NotFound, "upload_not_found");
        await TusWorld.AssertProblemAsync(await SendAsync(w.Host, HttpMethod.Delete, $"/api/uploads/interactive/{batch}", null, stranger), HttpStatusCode.NotFound, "upload_not_found");
        Assert.Contains("ingest.access.denied", await ActionsAsync(w));

        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/uploads/{items[0].Id}/cancel", null, w.LuciaPwa)).StatusCode);
        Assert.Equal("Cancelled", await w.StateAsync(items[0].Id!));
        Assert.Equal("Ready", await w.StateAsync(items[1].Id!));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/uploads/interactive/{batch}", null, w.LuciaPwa)).StatusCode);
        Assert.Equal("Cancelled", await w.StateAsync(items[1].Id!));
    }

    [Fact]
    public async Task A_backup_upload_is_not_found_by_the_cancel_route()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var backup = await w.RegisterAsync(w.Movil, 10);

        await TusWorld.AssertProblemAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/uploads/{backup.UploadId}/cancel", null, w.LuciaPwa), HttpStatusCode.NotFound, "upload_not_found");
        Assert.Equal("Ready", await w.StateAsync(backup.UploadId));
    }

    [Fact]
    public async Task The_limits_route_answers_devices_and_users()
    {
        await using var w = await TusWorld.StartAsync(fixture);

        foreach (var bearer in new[] { w.LuciaPwa, w.MovilToken })
        {
            var response = bearer == w.MovilToken
                ? await SendAsDevice(w, HttpMethod.Get, "/api/uploads/limits", null)
                : await SendAsync(w.Host, HttpMethod.Get, "/api/uploads/limits", null, bearer);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await JsonAsync(response);
            Assert.Equal(10 * GiB, body.GetProperty("maxFileBytes").GetInt64());
            Assert.Equal(64L << 20, body.GetProperty("maxPatchBytes").GetInt64());
            Assert.Equal(4, body.GetProperty("maxConcurrentPatches").GetInt32());
            Assert.Equal(500, body.GetProperty("maxBatchItems").GetInt32());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(w.Host, HttpMethod.Get, "/api/uploads/limits", null, null)).StatusCode);
    }

    [Fact]
    public async Task The_migration_leaves_the_backup_uploads_as_they_were()
    {
        var database = $"ingest_mig_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        await using var db = new IngestDbContext(new DbContextOptionsBuilder<IngestDbContext>()
            .UseNpgsql(fixture.ConnectionStringFor(database), n => n.MigrationsHistoryTable(IngestDbContext.MigrationsHistoryTable, IngestDbContext.Schema)).Options);
        var migrator = db.GetService<IMigrator>();
        var all = db.Database.GetMigrations().ToList();
        var interactive = all.FindIndex(m => m.EndsWith("_InteractiveUploads", StringComparison.Ordinal));
        Assert.True(interactive > 0, "missing migration InteractiveUploads");
        await migrator.MigrateAsync(all[interactive - 1]);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO ingest.uploads (\"Id\",\"DeviceId\",\"UserId\",\"CorrelationId\",\"GrantKey\",\"BaseNodeId\",\"RelativeDirectory\",\"FileName\",\"NodePath\",\"Sha256\",\"Size\",\"SourceMTime\",\"ReservedShareBytes\",\"State\",\"Offset\",\"LastActivityAt\",\"CancelRequested\",\"CreatedAt\") " +
            "VALUES ('u1', gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'g', gen_random_uuid(), '', 'a', 'a', repeat('a',64), 1, now(), 0, 'Ready', 0, now(), false, now())");

        await migrator.MigrateAsync();

        await using var command = db.Database.GetDbConnection().CreateCommand();
        await db.Database.OpenConnectionAsync();
        command.CommandText = "SELECT \"Kind\" || ':' || (\"DeviceId\" IS NOT NULL) || ':' || coalesce(\"NamePolicy\",'-') FROM ingest.uploads";
        Assert.Equal("Backup:true:-", await command.ExecuteScalarAsync());
        NpgsqlConnection.ClearAllPools();
    }

    [Fact]
    public async Task Reverting_the_migration_removes_the_interactive_uploads_instead_of_turning_them_into_backup_ones()
    {
        var database = $"ingest_mig_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        await using var db = new IngestDbContext(new DbContextOptionsBuilder<IngestDbContext>()
            .UseNpgsql(fixture.ConnectionStringFor(database), n => n.MigrationsHistoryTable(IngestDbContext.MigrationsHistoryTable, IngestDbContext.Schema)).Options);
        var migrator = db.GetService<IMigrator>();
        var all = db.Database.GetMigrations().ToList();
        var interactive = all.FindIndex(m => m.EndsWith("_InteractiveUploads", StringComparison.Ordinal));
        await migrator.MigrateAsync();
        foreach (var (id, kind, device) in new[] { ("b1", "Backup", "gen_random_uuid()"), ("i1", "Interactive", "NULL") })
        {
#pragma warning disable EF1002, EF1003 // constant test data
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO ingest.uploads (\"Id\",\"Kind\",\"DeviceId\",\"UserId\",\"CorrelationId\",\"GrantKey\",\"BaseNodeId\",\"RelativeDirectory\",\"FileName\",\"NodePath\",\"Sha256\",\"Size\",\"SourceMTime\",\"ReservedShareBytes\",\"State\",\"Offset\",\"LastActivityAt\",\"CancelRequested\",\"CreatedAt\") " +
                $"VALUES ('{id}', '{kind}', {device}, gen_random_uuid(), gen_random_uuid(), '{id}', gen_random_uuid(), '', 'a', 'a', repeat('a',64), 1, now(), 0, 'Ready', 0, now(), false, now())");
#pragma warning restore EF1002, EF1003
        }

        await migrator.MigrateAsync(all[interactive - 1]);

        await db.Database.OpenConnectionAsync();
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = "SELECT string_agg(\"Id\", ',') FROM ingest.uploads";
            Assert.Equal("b1", await command.ExecuteScalarAsync());
        }
        await migrator.MigrateAsync();
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = "SELECT string_agg(\"Id\" || ':' || \"Kind\", ',') FROM ingest.uploads";
            Assert.Equal("b1:Backup", await command.ExecuteScalarAsync());
        }
        NpgsqlConnection.ClearAllPools();
    }
}
