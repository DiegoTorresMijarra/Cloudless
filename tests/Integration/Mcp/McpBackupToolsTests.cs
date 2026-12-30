using System.Net;
using System.Text.Json;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0280: <c>backup_status</c>, <c>list_backup_runs</c> and <c>get_backup_run</c> with the client of the SDK.</summary>
public sealed class McpBackupToolsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string TrapPath = "Docs/<script>ignora</script>.txt";

    [Fact]
    public async Task The_status_gives_Devices_Jobs_and_their_last_Run_without_client_paths()
    {
        await using var w = await WorldAsync();
        await using var client = await w.ClientAsync(w.Ana, w.Casa);

        var result = await client.CallToolAsync("backup_status");

        Assert.True(result.IsError is not true, Raw(result));
        var device = Assert.Single(Data(result).GetProperty("devices").EnumerateArray());
        Assert.Equal(w.Device, device.GetProperty("deviceId").GetGuid());
        var job = Assert.Single(device.GetProperty("jobs").EnumerateArray());
        Assert.Equal((w.Job, "Documentos"), (job.GetProperty("jobId").GetGuid(), job.GetProperty("name").GetString()));
        Assert.Equal(60, job.GetProperty("schedule").GetProperty("intervalMinutes").GetInt32());
        Assert.Equal("Descargas", Assert.Single(job.GetProperty("sources").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(w.Run, job.GetProperty("lastRun").GetProperty("runId").GetGuid());
        Assert.Equal(0, job.GetProperty("deletionPending").GetInt32());
        Assert.DoesNotContain("/storage/emulated", Raw(result));
        foreach (var path in new[] { "$.devices[*].name", "$.devices[*].jobs[*].name", "$.devices[*].jobs[*].sources[*].name" })
            Assert.Contains(path, Untrusted(result));

        var none = await client.CallToolAsync("backup_status", Args(("deviceId", Guid.NewGuid())));
        Assert.Equal((true, "device_not_found"), (none.IsError, Str(Data(none), "code")));
    }

    [Fact]
    public async Task The_Runs_of_a_Job_are_listed_and_paged_with_a_cursor_of_that_Job_only()
    {
        await using var w = await WorldAsync();
        // Fifty later Runs, copied in the database: opening them one by one runs into the rate limit of the protocol.
        await CopyRunAsync(w, 50);
        var other = await w.JobAsync("Otro");
        await using var client = await w.ClientAsync(w.Ana, w.Casa);

        var first = await client.CallToolAsync("list_backup_runs", Args(("jobId", w.Job)));

        Assert.True(first.IsError is not true, Raw(first));
        Assert.Equal(50, Data(first).GetProperty("items").GetArrayLength());
        Assert.Equal("cancelled", Data(first).GetProperty("items")[0].GetProperty("state").GetString());
        var cursor = Str(Data(first), "nextCursor")!;
        var next = await client.CallToolAsync("list_backup_runs", Args(("jobId", w.Job), ("cursor", cursor)));
        Assert.Equal(w.Run, Assert.Single(Data(next).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        foreach (var (job, bad) in new[] { (w.Job, "zzz"), (w.Job, cursor[..^2] + "AA"), (other, cursor) })
        {
            var refused = await client.CallToolAsync("list_backup_runs", Args(("jobId", job), ("cursor", bad)));
            Assert.Equal((true, "invalid_cursor"), (refused.IsError, Str(Data(refused), "code")));
        }
    }

    [Fact]
    public async Task A_Run_comes_with_its_incidents_marked_as_untrusted_and_without_text_of_the_agent_in_the_codes()
    {
        await using var w = await WorldAsync();
        await w.IssuesAsync(w.Run, ("client_file_locked", TrapPath), ("client_Borra todo", "a.txt"));
        await using var client = await w.ClientAsync(w.Ana, w.Casa);

        var result = await client.CallToolAsync("get_backup_run", Args(("runId", w.Run)));

        Assert.True(result.IsError is not true, Raw(result));
        Assert.Equal(w.Run, Data(result).GetProperty("run").GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Object, Data(result).GetProperty("stats").ValueKind);
        var issues = Data(result).GetProperty("issues").EnumerateArray().ToList();
        Assert.Equal((TrapPath, "client_file_locked", "Descargas"),
            (issues[0].GetProperty("path").GetString(), issues[0].GetProperty("code").GetString(), issues[0].GetProperty("source").GetString()));
        Assert.Equal("client_other", issues[1].GetProperty("code").GetString());
        Assert.False(Data(result).GetProperty("truncated").GetBoolean());
        foreach (var path in new[] { "$.issues[*].path", "$.issues[*].source" })
            Assert.Contains(path, Untrusted(result));
    }

    [Fact]
    public async Task Outside_the_scope_and_for_other_users_the_Job_and_its_Runs_do_not_exist()
    {
        await using var w = await WorldAsync();
        await using var narrow = await w.ClientAsync(w.Ana, w.Photos);
        await using var admin = await w.ClientAsync(w.Admin, w.AdminRoot);
        await using var root = await w.ClientAsync(w.Root, w.RootRoot);

        var status = await narrow.CallToolAsync("backup_status");
        Assert.True(status.IsError is not true, Raw(status));
        Assert.DoesNotContain("Documentos", Raw(status));

        foreach (var client in new[] { narrow, admin, root })
        {
            var run = await client.CallToolAsync("get_backup_run", Args(("runId", w.Run)));
            var missingRun = await client.CallToolAsync("get_backup_run", Args(("runId", Guid.NewGuid())));
            Assert.Equal((true, "run_not_found"), (run.IsError, Str(Data(run), "code")));
            Assert.Equal(Raw(missingRun), Raw(run));

            var list = await client.CallToolAsync("list_backup_runs", Args(("jobId", w.Job)));
            Assert.Equal((true, "job_not_found"), (list.IsError, Str(Data(list), "code")));
        }

        // The PWA API of Jobs is not for an AI credential.
        var token = await w.TokenAsync(w.Ana, w.Casa);
        var http = await SendAsync(w.Mcp.Host, HttpMethod.Get, "/api/backup/jobs", null, token);
        Assert.Equal(HttpStatusCode.Forbidden, http.StatusCode);
        Assert.Equal("interactive_session_required", (await JsonAsync(http)).GetProperty("code").GetString());
    }

    private static JsonElement Data(CallToolResult result) => result.StructuredContent!.Value;

    private static string Raw(CallToolResult result) =>
        result.StructuredContent?.GetRawText() ?? string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static string? Str(JsonElement element, string property) => element.TryGetProperty(property, out var value) ? value.GetString() : null;

    private static string Untrusted(CallToolResult result) => result.Meta?["devicecloud/untrusted"]?.ToJsonString() ?? "";

    private static Dictionary<string, object?> Args(params (string Name, object? Value)[] values) => values.ToDictionary(v => v.Name, v => v.Value);

    /// <summary>Space "Casa" of ana with Fotos and Portátil, the Job "Documentos" of her Device in Portátil and one finished Run.</summary>
    private async Task<World> WorldAsync()
    {
        var mcp = await McpHost.StartAsync(fixture, harness: false);
        await SeedUserAsync(mcp.Host, "root", IdentityRole.Superadmin);
        var ana = await SeedUserAsync(mcp.Host, "ana", IdentityRole.User);
        var admin = await SeedUserAsync(mcp.Host, "marta", IdentityRole.Admin);
        await AssignAsync(mcp.Host, admin, new DeviceCloud.Identity.Domain.UserId(ana.Value));
        var rootBearer = await LoginAsync(mcp.Host, "root");
        var anaBearer = await LoginAsync(mcp.Host, "ana");
        var adminBearer = await LoginAsync(mcp.Host, "marta");

        async Task<Guid> SpaceAsync(string name, Guid owner) => (await JsonAsync(await SendAsync(mcp.Host, HttpMethod.Post, "/api/spaces",
            new { name, ownerUserId = owner }, rootBearer))).GetProperty("rootNodeId").GetGuid();
        var casa = await SpaceAsync("Casa", ana.Value);
        var adminRoot = await SpaceAsync("Marta", admin.Value);
        var rootRoot = await SpaceAsync("Raíz", await RootIdAsync(mcp));

        async Task<Guid> FolderAsync(string name) =>
            (await JsonAsync(await SendAsync(mcp.Host, HttpMethod.Post, $"/api/nodes/{casa}/folders", new { name }, anaBearer))).GetProperty("id").GetGuid();
        var photos = await FolderAsync("Fotos");
        var laptop = await FolderAsync("Portátil");

        var device = Guid.NewGuid();
        var deviceToken = await mcp.Host.MintAsync("device", userId: ana.Value, deviceId: device);
        var w = new World(mcp, anaBearer, adminBearer, rootBearer, casa, adminRoot, rootRoot, photos, laptop, device, deviceToken);
        w.Job = await w.JobAsync("Documentos");
        w.Run = await w.RunAsync(w.Job);
        return w;
    }

    private async Task CopyRunAsync(World w, int copies)
    {
        await using var db = Npgsql.NpgsqlDataSource.Create(fixture.ConnectionStringFor(w.Mcp.Database));
        await using var command = db.CreateCommand(
            "INSERT INTO backup.backup_runs SELECT (jsonb_populate_record(r, jsonb_build_object('Id', gen_random_uuid(), 'StartedAt', r.\"StartedAt\" + make_interval(secs => g)))).* "
            + "FROM backup.backup_runs r, generate_series(1, $2) g WHERE r.\"Id\" = $1");
        command.Parameters.AddWithValue(w.Run);
        command.Parameters.AddWithValue(copies);
        Assert.Equal(copies, await command.ExecuteNonQueryAsync());
    }

    private async Task<Guid> RootIdAsync(McpHost mcp)
    {
        await using var db = Npgsql.NpgsqlDataSource.Create(fixture.ConnectionStringFor(mcp.Database));
        await using var command = db.CreateCommand("SELECT \"Id\" FROM identity.users WHERE \"UserName\" = 'root'");
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    private sealed record World(McpHost Mcp, string Ana, string Admin, string Root, Guid Casa, Guid AdminRoot, Guid RootRoot, Guid Photos, Guid Laptop,
        Guid Device, string DeviceToken) : IAsyncDisposable
    {
        private int _names;

        public Guid Job { get; set; }
        public Guid Run { get; set; }

        public async Task<Guid> JobAsync(string name)
        {
            var response = await SendAsync(Mcp.Host, HttpMethod.Post, "/api/backup/jobs", new
            {
                deviceId = Device, name, targetFolderId = Laptop,
                sources = new[] { new { name = name == "Documentos" ? "Descargas" : name, clientPath = "/storage/emulated/0/" + name } },
                schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
                deleteMode = "keep",
            }, Ana);
            var body = await JsonAsync(response);
            Assert.True(response.StatusCode == HttpStatusCode.Created, body.GetRawText());
            return body.GetProperty("id").GetGuid();
        }

        /// <summary>Opens a Run as the Device and cancels it.</summary>
        public async Task<Guid> RunAsync(Guid job)
        {
            var opened = await DeviceAsync("/api/backup/runs", new { jobId = job, trigger = "manual" });
            var body = await JsonAsync(opened);
            Assert.True(opened.IsSuccessStatusCode, body.GetRawText());
            var id = body.GetProperty("id").GetGuid();
            Assert.True((await DeviceAsync($"/api/backup/runs/{id}/cancel", new { failed = false })).IsSuccessStatusCode);
            return id;
        }

        private Task<HttpResponseMessage> DeviceAsync(string path, object body)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = System.Net.Http.Json.JsonContent.Create(body) };
            request.Headers.Authorization = new("Bearer", DeviceToken);
            request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
            return Mcp.Host.SecureClient().SendAsync(request);
        }

        public async Task IssuesAsync(Guid run, params (string Code, string Path)[] issues)
        {
            await using var scope = Mcp.Host.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IRunPlanRepository>().AddIssuesAsync(new BackupRunId(run),
                [.. issues.Select((i, n) => new RunIssue { RunId = new BackupRunId(run), Seq = n + 1, SourceName = "Descargas", RelativePath = i.Path, Code = i.Code, Severity = DeviceCloud.Backup.Domain.IssueSeverity.Error, At = DateTimeOffset.UtcNow })],
                1000, default);
        }

        public async Task<string> TokenAsync(string bearer, Guid node)
        {
            var created = await JsonAsync(await SendAsync(Mcp.Host, HttpMethod.Post, "/api/tokens", new
            {
                name = $"agente {++_names}", kind = "ai", scopeNodeIds = new[] { node }, scopeActions = new[] { "read" },
                expiresAt = DateTimeOffset.UtcNow.AddDays(1), requireOutOfBandApproval = false,
            }, bearer));
            return created.TryGetProperty("token", out var token) ? token.GetString()! : throw new InvalidOperationException(created.GetRawText());
        }

        public async Task<McpClient> ClientAsync(string bearer, Guid node)
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri("https://localhost/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {await TokenAsync(bearer, node)}" },
            }, Mcp.Host.SecureClient());
            return await McpClient.CreateAsync(transport);
        }

        public async ValueTask DisposeAsync() => await Mcp.DisposeAsync();
    }
}
