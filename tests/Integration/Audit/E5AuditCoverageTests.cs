using System.Net;
using System.Reflection;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Integration.Tests.Ingest.Tus;
using DeviceCloud.Settings.Contracts;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Tests.Tus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Audit;

/// <summary>
/// Issue 0177: the audit of what E5 adds. Every new action, or new path to an older one, is provoked over HTTP and read back with
/// <c>GET /api/admin/audit</c>. What other suites already pin (the Details of each settings change, the aggregation of each module) is not repeated.
/// </summary>
public sealed class E5AuditCoverageTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string TrashDays = "Storage:DefaultTrashDays";

    /// <summary>New action or new path, and the test of this class that provokes it.</summary>
    private static readonly (string Action, string Path, string Test)[] Table =
    [
        (SettingsAuditActions.Changed, "PUT /api/admin/settings/{key}", nameof(A_settings_change_and_its_reset_are_visible_to_the_superadmin_only)),
        (SettingsAuditActions.Reset, "POST /api/admin/settings/{key}/reset", nameof(A_settings_change_and_its_reset_are_visible_to_the_superadmin_only)),
        (SettingsAuditActions.AccessDenied, "settings by an admin", nameof(Repeated_settings_denials_are_one_entry_with_repeatCount)),
        (StorageAuditActions.NodeMoved, "PATCH /api/nodes/{id} across Spaces", nameof(A_move_across_Spaces_is_seen_by_the_admin_of_each_side)),
        (StorageAuditActions.NodeMovedIn, "PATCH /api/nodes/{id} across Spaces", nameof(A_move_across_Spaces_is_seen_by_the_admin_of_each_side)),
        (StorageAuditActions.VersionCreated, "interactive tus upload", nameof(An_interactive_upload_is_a_Version_created_by_the_user)),
        (IngestAuditActions.AccessDenied, "tus on a foreign interactive upload", nameof(A_foreign_interactive_upload_is_an_ingest_denial)),
        (IngestAuditActions.HashMismatch, "interactive tus upload with another content", nameof(An_interactive_upload_with_another_content_is_audited)),
        (IngestAuditActions.Failed, "interactive tus upload that cannot be committed", nameof(An_interactive_upload_refused_at_finalization_is_audited)),
        (StorageAuditActions.ZipPrepared, "POST /api/nodes/{id}/zip-tickets", nameof(A_zip_by_the_superadmin_is_audited_with_its_size)),
        (StorageAuditActions.SuperadminAccess, "POST /api/nodes/{id}/zip-tickets", nameof(A_zip_by_the_superadmin_is_audited_with_its_size)),
        (StorageAuditActions.AccessDenied, "content-tickets, zip-tickets, path-lookup", nameof(The_new_Storage_routes_audit_their_denials)),
        (BackupAuditActions.AccessDenied, "GET /api/admin/backup/active-reservations", nameof(The_superadmin_query_of_reservations_audits_its_denial)),
        (IdentityAuditActions.SecurityNoticeAcknowledged, "POST /api/me/security-notices/{id}/acknowledge", nameof(An_acknowledged_security_notice_is_audited)),
    ];

    private sealed record Admins(string Root, Guid Marta, string MartaBearer, Guid Jorge, string JorgeBearer);

    private static async Task<Admins> AdminsAsync(TusWorld w)
    {
        await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);
        var marta = await SeedUserAsync(w.Host, "marta", IdentityRole.Admin);
        var jorge = await SeedUserAsync(w.Host, "jorge", IdentityRole.Admin);
        return new Admins(await LoginAsync(w.Host, "root"), marta.Value, await LoginAsync(w.Host, "marta"), jorge.Value, await LoginAsync(w.Host, "jorge"));
    }

    private static async Task<List<JsonElement>> AuditAsync(TusWorld w, string bearer, string action)
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, $"/api/admin/audit?limit=200&action={action}", null, bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await JsonAsync(response)).GetProperty("items").EnumerateArray()];
    }

    private static (string?, Guid, string?) Who(JsonElement entry) =>
        (entry.GetProperty("principal").GetProperty("type").GetString(), entry.GetProperty("principal").GetProperty("id").GetGuid(),
            entry.GetProperty("outcome").GetString());

    private static Guid? Id(JsonElement entry, string name) =>
        entry.GetProperty(name).ValueKind == JsonValueKind.Null ? null : entry.GetProperty(name).GetGuid();

    private static JsonElement Data(JsonElement entry) => entry.GetProperty("details").GetProperty("data");

    private static async Task<HttpStatusCode> SettingAsync(TusWorld w, HttpMethod method, string path, string bearer, string? ifMatch, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        request.Headers.Authorization = new("Bearer", bearer);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return (await w.Host.SecureClient().SendAsync(request)).StatusCode;
    }

    [Fact]
    public void The_table_names_real_tests_and_covers_every_action_E5_adds()
    {
        var facts = GetType().GetMethods().Where(m => m.GetCustomAttribute<FactAttribute>() is not null).Select(m => m.Name).ToHashSet();
        Assert.All(Table, row => Assert.Contains(row.Test, facts));
        var covered = Table.Select(r => r.Action).ToHashSet();
        var settings = typeof(SettingsAuditActions).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);
        string[] e5 = [.. settings, StorageAuditActions.ZipPrepared, StorageAuditActions.NodeMovedIn, IdentityAuditActions.SecurityNoticeAcknowledged];
        Assert.Empty(e5.Except(covered));
    }

    [Fact]
    public async Task A_settings_change_and_its_reset_are_visible_to_the_superadmin_only()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);
        var route = $"/api/admin/settings/{TrashDays}";
        var all = await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, "/api/admin/settings", null, a.Root));
        var version = all.EnumerateArray().Single(e => e.GetProperty("key").GetString() == TrashDays).GetProperty("version").GetInt32();

        Assert.Equal(HttpStatusCode.OK, await SettingAsync(w, HttpMethod.Put, route, a.Root, $"\"{version}\"", new { value = 14 }));
        Assert.Equal(HttpStatusCode.OK, await SettingAsync(w, HttpMethod.Post, $"{route}/reset", a.Root, $"\"{version + 1}\"", null));

        var changed = Assert.Single(await AuditAsync(w, a.Root, SettingsAuditActions.Changed));
        Assert.Equal((TrashDays, "30", "14"),
            (Data(changed).GetProperty("key").GetString(), Data(changed).GetProperty("oldValue").GetString(), Data(changed).GetProperty("newValue").GetString()));
        Assert.Equal(("User", "Succeeded", (Guid?)null), (Who(changed).Item1, Who(changed).Item3, Id(changed, "spaceId")));
        var reset = Assert.Single(await AuditAsync(w, a.Root, SettingsAuditActions.Reset));
        Assert.Equal(Who(changed), Who(reset));
        Assert.Empty(await AuditAsync(w, a.MartaBearer, "settings.*"));
        Assert.Empty(await AuditAsync(w, a.JorgeBearer, "settings.*"));
    }

    [Fact]
    public async Task Repeated_settings_denials_are_one_entry_with_repeatCount()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);

        for (var i = 0; i < 20; i++)
            Assert.Equal(HttpStatusCode.Forbidden, await SettingAsync(w, HttpMethod.Put, $"/api/admin/settings/{TrashDays}", a.MartaBearer, "\"0\"", new { value = 14 }));

        var denied = Assert.Single(await AuditAsync(w, a.Root, SettingsAuditActions.AccessDenied));
        Assert.Equal(("User", a.Marta, "Denied"), Who(denied));
        Assert.Equal(20, denied.GetProperty("repeatCount").GetInt32());
    }

    [Fact]
    public async Task A_move_across_Spaces_is_seen_by_the_admin_of_each_side()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);
        async Task<(Guid Id, Guid Root)> SpaceAsync(string name, Guid admin)
        {
            var created = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = w.Lucia }, a.Root);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var body = await JsonAsync(created);
            var id = body.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.NoContent,
                (await SendAsync(w.Host, HttpMethod.Put, $"/api/admin/admins/{admin}/assignments/spaces/{id}", null, a.Root)).StatusCode);
            return (id, body.GetProperty("rootNodeId").GetGuid());
        }

        var origin = await SpaceAsync("Lucía", a.Marta);
        var destination = await SpaceAsync("Fotos familia", a.Jorge);
        var viajes = await InteractiveTusTests.FolderAsync(w, origin.Root, "Viajes");
        var moved = await SendAsync(w.Host, HttpMethod.Patch, $"/api/nodes/{viajes}", new { parentId = destination.Root, confirm = true }, w.LuciaPwa);
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());

        var outEntry = Assert.Single(await AuditAsync(w, a.MartaBearer, StorageAuditActions.NodeMoved));
        Assert.Equal(("User", w.Lucia, "Succeeded"), Who(outEntry));
        Assert.Equal(((Guid?)origin.Id, (Guid?)viajes), (Id(outEntry, "spaceId"), Id(outEntry, "nodeId")));
        var inEntry = Assert.Single(await AuditAsync(w, a.JorgeBearer, StorageAuditActions.NodeMovedIn));
        Assert.Equal(("User", w.Lucia, "Succeeded"), Who(inEntry));
        Assert.Equal(((Guid?)destination.Id, (Guid?)viajes), (Id(inEntry, "spaceId"), Id(inEntry, "nodeId")));
        Assert.Equal(destination.Id, Data(inEntry).GetProperty("toSpaceId").GetGuid());
        Assert.Empty(await AuditAsync(w, a.MartaBearer, StorageAuditActions.NodeMovedIn));
        Assert.Empty(await AuditAsync(w, a.JorgeBearer, StorageAuditActions.NodeMoved));
    }

    [Fact]
    public async Task An_interactive_upload_is_a_Version_created_by_the_user()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);
        var t = await InteractiveTusTests.RegisterAsync(w, 4096);
        var status = await InteractiveTusTests.UploadAsync(w, t);
        InteractiveTusTests.AssertCommitted(status, "a.pdf");

        var created = Assert.Single(await AuditAsync(w, a.Root, StorageAuditActions.VersionCreated));

        Assert.Equal(("User", w.Lucia, "Succeeded"), Who(created));
        Assert.Equal((Guid?)w.PersonalSpace, Id(created, "spaceId"));
        var details = created.GetProperty("details").GetRawText();
        Assert.DoesNotContain(t.UploadId, details, StringComparison.Ordinal);
        Assert.DoesNotContain("path", details, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ticket", details, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_foreign_interactive_upload_is_an_ingest_denial()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);
        var t = await InteractiveTusTests.RegisterAsync(w, 4096);
        var (_, location) = await InteractiveTusTests.CreateAsync(w, t);
        var (pablo, token) = await InteractiveTusTests.PabloAsync(w);

        using var refused = await InteractiveTusTests.Pwa(w, token).PatchAsync(location, 0, t.Data.OpenAt(0));

        Assert.False(refused.IsSuccessStatusCode);
        var denied = Assert.Single(await AuditAsync(w, a.Root, IngestAuditActions.AccessDenied));
        Assert.Equal(("User", pablo, "Denied"), Who(denied));
    }

    [Fact]
    public async Task An_interactive_upload_with_another_content_is_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);
        var t = await InteractiveTusTests.RegisterAsync(w, 4096, sha256: "sha256:" + new string('0', 64));
        var (client, location) = await InteractiveTusTests.CreateAsync(w, t);

        using var patched = await InteractiveTusTests.PatchRestAsync(client, location, t);

        var failed = Assert.Single(await AuditAsync(w, a.Root, IngestAuditActions.HashMismatch));
        Assert.Equal(("User", w.Lucia, "Failed"), Who(failed));
    }

    [Fact]
    public async Task An_interactive_upload_refused_at_finalization_is_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);
        var docs = await InteractiveTusTests.FolderAsync(w, w.PersonalRoot, "Docs");
        await InteractiveTusTests.UploadAsync(w, await InteractiveTusTests.RegisterAsync(w, 1000, "a.txt", parent: docs));
        var file = (Guid)(await w.ScalarAsync("SELECT \"NodeId\" FROM storage.file_versions LIMIT 1"))!;
        var (pablo, token) = await InteractiveTusTests.PabloAsync(w);
        await InteractiveTusTests.AclAsync(w, docs, pablo, ["read", "write"], []);
        await InteractiveTusTests.AclAsync(w, file, pablo, ["read"], ["write"]);
        var t = await InteractiveTusTests.RegisterAsync(w, 2000, "a.txt", parent: docs, bearer: token);
        var (client, location) = await InteractiveTusTests.CreateAsync(w, t);

        using var patched = await InteractiveTusTests.PatchRestAsync(client, location, t);

        await InteractiveTusTests.AssertDeniedAsync(w, t);
        var failed = Assert.Single(await AuditAsync(w, a.Root, IngestAuditActions.Failed));
        Assert.Equal(("User", pablo, "Failed"), Who(failed));
        Assert.Equal(("denied", "2000"), (Data(failed).GetProperty("failure").GetString(), Data(failed).GetProperty("size").GetString()));
    }

    [Fact]
    public async Task A_zip_by_the_superadmin_is_audited_with_its_size()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);
        var folder = await InteractiveTusTests.FolderAsync(w, w.PersonalRoot, "Viajes");
        await InteractiveTusTests.UploadAsync(w, await InteractiveTusTests.RegisterAsync(w, 4096, parent: folder));

        var issued = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{folder}/zip-tickets", null, a.Root);
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);

        var prepared = Assert.Single(await AuditAsync(w, a.Root, StorageAuditActions.ZipPrepared));
        Assert.Equal("Succeeded", Who(prepared).Item3);
        Assert.Equal(((Guid?)folder, (Guid?)w.PersonalSpace), (Id(prepared, "nodeId"), Id(prepared, "spaceId")));
        Assert.Equal(("1", "4096"), (Data(prepared).GetProperty("fileCount").ToString(), Data(prepared).GetProperty("totalBytes").ToString()));
        var access = Assert.Single(await AuditAsync(w, a.Root, StorageAuditActions.SuperadminAccess), e => Id(e, "nodeId") == folder);
        Assert.Equal(Who(prepared), Who(access));
    }

    [Fact]
    public async Task The_new_Storage_routes_audit_their_denials()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);
        var viajes = await InteractiveTusTests.FolderAsync(w, w.PersonalRoot, "Viajes");
        var docs = await InteractiveTusTests.FolderAsync(w, w.PersonalRoot, "Docs");
        await InteractiveTusTests.UploadAsync(w, await InteractiveTusTests.RegisterAsync(w, 4096));
        var file = (Guid)(await w.ScalarAsync("SELECT \"NodeId\" FROM storage.file_versions LIMIT 1"))!;
        var (pablo, token) = await InteractiveTusTests.PabloAsync(w);

        var calls = new (string Path, object? Body, Guid Node)[]
        {
            ($"/api/nodes/{file}/content-tickets", new { disposition = "attachment" }, file),
            ($"/api/nodes/{viajes}/zip-tickets", null, viajes),
            ($"/api/nodes/{docs}/path-lookup", new { paths = new[] { "a.txt" } }, docs),
        };
        foreach (var call in calls)
        {
            var response = await SendAsync(w.Host, HttpMethod.Post, call.Path, call.Body, token);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        var denied = await AuditAsync(w, a.Root, StorageAuditActions.AccessDenied);
        Assert.All(denied, e => Assert.Equal(("User", pablo, "Denied"), Who(e)));
        Assert.Equal(calls.Select(c => (Guid?)c.Node).Order(), denied.Select(e => Id(e, "nodeId")).Order());
    }

    [Fact]
    public async Task The_superadmin_query_of_reservations_audits_its_denial()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);

        var response = await SendAsync(w.Host, HttpMethod.Get, "/api/admin/backup/active-reservations", null, a.MartaBearer);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var denied = Assert.Single(await AuditAsync(w, a.Root, BackupAuditActions.AccessDenied));
        Assert.Equal(("User", a.Marta, "Denied"), Who(denied));
    }

    [Fact]
    public async Task An_acknowledged_security_notice_is_audited()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var a = await AdminsAsync(w);
        var pablo = await SeedUserAsync(w.Host, "pablo", IdentityRole.User);
        await AssignAsync(w.Host, new(a.Marta), pablo);
        var reset = await SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{pablo.Value}/password-reset", null, a.MartaBearer);
        Assert.Equal(HttpStatusCode.Created, reset.StatusCode);
        var url = (await JsonAsync(reset)).GetProperty("resetUrl").GetString()!;
        const string password = "correct horse battery staple 2";
        var accepted = await SendAsync(w.Host, HttpMethod.Post, "/api/invitations/accept", new { token = url[(url.IndexOf('#') + 1)..], password }, null);
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        var bearer = await LoginAsync(w.Host, "pablo", password);
        var notices = await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, "/api/me/security-notices", null, bearer));
        var id = notices.EnumerateArray().Single().GetProperty("id").GetGuid();

        var ack = await SendAsync(w.Host, HttpMethod.Post, $"/api/me/security-notices/{id}/acknowledge", null, bearer);
        Assert.Equal(HttpStatusCode.NoContent, ack.StatusCode);

        // The entry is about the user whose notice it is; the notice itself goes in the Details.
        var entry = Assert.Single(await AuditAsync(w, a.Root, IdentityAuditActions.SecurityNoticeAcknowledged));
        Assert.Equal(("User", pablo.Value, "Succeeded"), Who(entry));
        Assert.Equal((Guid?)pablo.Value, Id(entry, "targetId"));
        Assert.Equal(id, Data(entry).GetProperty("noticeId").GetGuid());
    }
}

/// <summary>
/// Issue 0177: no ticket in the audit table nor in the logs, for both kinds of ticket. It redirects <see cref="Console.Out"/>, so it never runs in parallel.
/// </summary>
[Collection("ObservabilityEnvironment")]
public sealed class E5TicketLeakTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    [Fact]
    public async Task No_download_ticket_reaches_the_audit_table_or_the_logs()
    {
        var original = Console.Out;
        var written = new StringWriter();
        var sink = TextWriter.Synchronized(written);
        Console.SetOut(sink);
        try
        {
            var tickets = new List<string>();
            string audit;
            await using (var w = await TusWorld.StartAsync(fixture, new Dictionary<string, string>
            {
                ["Logging:LogLevel:Default"] = "Trace",
                ["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace",
            }))
            {
                var folder = await InteractiveTusTests.FolderAsync(w, w.PersonalRoot, "Viajes");
                await InteractiveTusTests.UploadAsync(w, await InteractiveTusTests.RegisterAsync(w, 4096, parent: folder));
                var file = (Guid)(await w.ScalarAsync("SELECT \"NodeId\" FROM storage.file_versions LIMIT 1"))!;
                var client = w.Host.SecureClient();
                // A ticket is redeemed only while its Session is alive: a real login, not a minted token.
                var lucia = await LoginAsync(w.Host, "lucia");
                foreach (var (path, body) in new (string, object?)[]
                {
                    ($"/api/nodes/{file}/content-tickets", new { disposition = "attachment" }),
                    ($"/api/nodes/{file}/content-tickets", new { disposition = "attachment" }),
                    ($"/api/nodes/{folder}/zip-tickets", null),
                })
                {
                    var issued = await SendAsync(w.Host, HttpMethod.Post, path, body, lucia);
                    Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
                    var url = (await JsonAsync(issued)).GetProperty("url").GetString()!;
                    var got = await client.GetAsync(url);
                    Assert.True(got.StatusCode == HttpStatusCode.OK, $"{path}: {got.StatusCode}");
                    tickets.Add(url["/api/content/".Length..]);
                }
                await using var scope = w.Host.Factory.Services.CreateAsyncScope();
                var rows = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().ToListAsync();
                audit = JsonSerializer.Serialize(rows);
            }

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!Logs().Contains("/api/content/") && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            var logs = Logs();
            // Without these, the absence of the ticket would prove nothing.
            Assert.Contains("/api/content/", logs);
            Assert.Contains(StorageAuditActions.ZipPrepared, audit);
            Assert.All(tickets, ticket =>
            {
                Assert.True(!audit.Contains(ticket, StringComparison.Ordinal), "A ticket reached the audit table");
                Assert.True(!logs.Contains(ticket, StringComparison.Ordinal), "A ticket reached the logs");
            });
        }
        finally
        {
            Console.SetOut(original);
        }

        // The synchronized writer locks itself: read under the same lock, the logger may still be flushing.
        string Logs() { lock (sink) return written.ToString(); }
    }
}
