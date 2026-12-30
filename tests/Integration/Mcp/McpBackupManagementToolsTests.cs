using System.Net;
using System.Text.Json;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using World = DeviceCloud.Integration.Tests.Mcp.McpDestructiveToolsTests.World;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issue 0290: the four tools that manage Jobs and Runs only leave a request; the owner approves it (ADR-0036).</summary>
public sealed class McpBackupManagementToolsTests(IdentityDatabaseFixture database) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly string[] ReadOnly = ["read"];

    private Task<World> WorldAsync() => McpDestructiveToolsTests.WorldAsync(database, "2024");

    private static async Task<Guid> DeviceAsync(World w, Guid? owner = null)
    {
        var user = owner ?? w.User;
        var device = Guid.NewGuid();
        // The user first: the Device row needs it.
        await w.Mcp.Host.MintAsync("pwa", userId: user);
        await using var scope = w.Mcp.Host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDeviceRepository>().AddAsync(Device.Link(new DeviceId(device), new UserId(user),
            "Portátil", DevicePlatform.Windows, new SessionId(device), DateTimeOffset.UtcNow), CancellationToken.None);
        return device;
    }

    private static Dictionary<string, object?> Create(Guid device, Guid target, string path = "C:\\Users\\ana\\Documents") => new()
    {
        ["deviceId"] = device,
        ["name"] = "Documentos",
        ["targetFolderId"] = target,
        ["sources"] = new[] { new { name = "Documentos", clientPath = path } },
        ["schedule"] = new { kind = "interval", intervalMinutes = 1440, timeZone = "Europe/Madrid" },
    };

    private static async Task<(Guid Job, int Revision)> JobAsync(World w, Guid device, Guid target)
    {
        var response = await SendAsync(w.Mcp.Host, HttpMethod.Post, "/api/backup/jobs", Create(device, target), w.Bearer);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var job = await JsonAsync(response);
        return (job.GetProperty("id").GetGuid(), job.GetProperty("revision").GetInt32());
    }

    private static async Task<JsonElement> JobsAsync(World w, Guid device) =>
        (await JsonAsync(await SendAsync(w.Mcp.Host, HttpMethod.Get, $"/api/backup/jobs?deviceId={device}", null, w.Bearer))).GetProperty("items");

    /// <summary>A Run opened by the Device of the Job, as the agent does.</summary>
    private static async Task<Guid> OpenRunAsync(World w, Guid device, Guid job)
    {
        var token = await w.Mcp.Host.MintAsync("device", userId: w.User, deviceId: device, sessionId: device);
        var http = w.Mcp.Host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", token);
        http.DefaultRequestHeaders.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        var response = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, "/api/backup/runs", new { jobId = job, trigger = "manual" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<string> RunStateAsync(World w, Guid run) =>
        (await JsonAsync(await SendAsync(w.Mcp.Host, HttpMethod.Get, $"/api/backup/runs/{run}", null, w.Bearer))).GetProperty("state").GetString()!;

    private async Task<bool> CleanedUpAsync(World w, Guid run)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionStringFor(w.Mcp.Database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""SELECT "CleanupCompletedAt" IS NOT NULL FROM backup.backup_runs WHERE "Id" = $1""", connection);
        command.Parameters.AddWithValue(run);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static string Raw(CallToolResult result) => result.StructuredContent?.GetRawText() ?? "";

    private static string? Text(CallToolResult result, string property) =>
        result.StructuredContent is { } content && content.TryGetProperty(property, out var value) ? value.GetString() : null;

    private static Guid Requested(CallToolResult result)
    {
        Assert.True(Text(result, "status") == "approval_required", Raw(result));
        return result.StructuredContent!.Value.GetProperty("approvalId").GetGuid();
    }

    private static async Task<(string? Status, string? Failure)> ApprovedAsync(World w, Guid id)
    {
        await w.ApproveAsync(id);
        var detail = await w.DetailAsync(id);
        return (detail.GetProperty("status").GetString(),
            detail.TryGetProperty("failureCode", out var code) ? code.GetString() : null);
    }

    [Fact]
    public async Task A_Job_is_only_created_when_the_owner_approves_it()
    {
        await using var w = await WorldAsync();
        var device = await DeviceAsync(w);
        var target = await w.FolderAsync("Portátil");
        var ai = await w.ClientAsync(oob: false, confirm: true, actions: ReadOnly);

        var id = Requested(await ai.CallToolAsync("create_backup_job", Create(device, target)));

        Assert.Empty(w.Asked);
        Assert.Equal(0, (await JobsAsync(w, device)).GetArrayLength());
        Assert.Equal(("succeeded", (string?)null), await ApprovedAsync(w, id));
        var job = Assert.Single((await JobsAsync(w, device)).EnumerateArray().ToList());
        Assert.Equal("Documentos", job.GetProperty("name").GetString());
        Assert.Equal(["User"], await w.AuditPrincipalsAsync("backup.job.created"));
        Assert.Contains(id.ToString(), await w.AuditDetailsAsync("backup.job.created"));
    }

    [Fact]
    public async Task The_summary_warns_about_what_the_AI_will_read_and_a_sensitive_source()
    {
        await using var w = await WorldAsync();
        var device = await DeviceAsync(w);
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: ReadOnly);

        var id = Requested(await ai.CallToolAsync("create_backup_job", Create(device, w.Folder, "C:\\Users\\ana\\.ssh")));

        var summary = (await w.DetailAsync(id)).GetProperty("summary").GetString();
        Assert.Contains("La IA que lo pide podrá leer lo que copie este Job", summary);
        Assert.Contains("Este origen suele contener credenciales", summary);
    }

    [Fact]
    public async Task A_Device_of_another_user_a_folder_out_of_scope_and_a_network_path_leave_no_request()
    {
        await using var w = await WorldAsync();
        var device = await DeviceAsync(w);
        var foreign = await DeviceAsync(w, Guid.NewGuid());
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: ReadOnly);
        var outside = await w.ClientAsync(oob: true, confirm: true, actions: ReadOnly, scope: w.Other);

        var notMine = await ai.CallToolAsync("create_backup_job", Create(foreign, w.Folder));
        var unreadable = await outside.CallToolAsync("create_backup_job", Create(device, w.Folder));
        var network = await ai.CallToolAsync("create_backup_job", Create(device, w.Folder, "\\\\nas\\fotos"));

        Assert.Equal(("device_not_found", "node_not_found", "invalid_client_path"),
            (Text(notMine, "code"), Text(unreadable, "code"), Text(network, "code")));
        Assert.Equal("network_path_not_supported", network.StructuredContent!.Value.GetProperty("details").GetProperty("reason").GetString());
        Assert.DoesNotContain("nas", Raw(network));
        Assert.Equal(0, await w.RequestsAsync());
    }

    [Fact]
    public async Task An_update_changes_only_what_was_sent()
    {
        await using var w = await WorldAsync();
        var device = await DeviceAsync(w);
        var (job, revision) = await JobAsync(w, device, w.Folder);
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: ReadOnly);

        var id = Requested(await ai.CallToolAsync("update_backup_job",
            new Dictionary<string, object?> { ["jobId"] = job, ["revision"] = revision, ["name"] = "Otro nombre" }));

        Assert.Equal(("succeeded", (string?)null), await ApprovedAsync(w, id));
        var updated = Assert.Single((await JobsAsync(w, device)).EnumerateArray().ToList());
        Assert.Equal(("Otro nombre", revision + 1), (updated.GetProperty("name").GetString(), updated.GetProperty("revision").GetInt32()));
        Assert.Equal(1440, updated.GetProperty("schedule").GetProperty("intervalMinutes").GetInt32());
        Assert.Single(updated.GetProperty("sources").EnumerateArray());
    }

    [Fact]
    public async Task A_revision_changed_before_the_approval_fails_it()
    {
        await using var w = await WorldAsync();
        var device = await DeviceAsync(w);
        var (job, revision) = await JobAsync(w, device, w.Folder);
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: ReadOnly);
        var id = Requested(await ai.CallToolAsync("update_backup_job",
            new Dictionary<string, object?> { ["jobId"] = job, ["revision"] = revision, ["name"] = "De la IA" }));

        var body = Create(device, w.Folder);
        body["name"] = "De ana";
        var put = new HttpRequestMessage(HttpMethod.Put, $"/api/backup/jobs/{job}") { Content = System.Net.Http.Json.JsonContent.Create(body) };
        put.Headers.Authorization = new("Bearer", w.Bearer);
        put.Headers.TryAddWithoutValidation("If-Match", $"\"{revision}\"");
        var edited = await w.Mcp.Host.SecureClient().SendAsync(put);
        Assert.True(edited.IsSuccessStatusCode, await edited.Content.ReadAsStringAsync());

        Assert.Equal(("failed", "approval_target_changed"), await ApprovedAsync(w, id));
        var after = Assert.Single((await JobsAsync(w, device)).EnumerateArray().ToList());
        Assert.Equal("De ana", after.GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_Job_is_only_deleted_by_approval_even_with_a_client_that_can_be_asked()
    {
        await using var w = await WorldAsync();
        var device = await DeviceAsync(w);
        var (job, _) = await JobAsync(w, device, w.Folder);
        var ai = await w.ClientAsync(oob: false, confirm: true);

        var id = Requested(await ai.CallToolAsync("delete_backup_job", new Dictionary<string, object?> { ["jobId"] = job }));

        Assert.Empty(w.Asked);
        Assert.Equal(1, (await JobsAsync(w, device)).GetArrayLength());
        Assert.Equal(("succeeded", (string?)null), await ApprovedAsync(w, id));
        Assert.Equal(0, (await JobsAsync(w, device)).GetArrayLength());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Run_is_cancelled_by_approval_unless_it_finished_first(bool finishedFirst)
    {
        await using var w = await WorldAsync();
        var device = await DeviceAsync(w);
        var (job, _) = await JobAsync(w, device, w.Folder);
        var run = await OpenRunAsync(w, device, job);
        var ai = await w.ClientAsync(oob: true, confirm: true, actions: ReadOnly);
        var id = Requested(await ai.CallToolAsync("cancel_backup_run", new Dictionary<string, object?> { ["runId"] = run }));

        if (finishedFirst)
            Assert.True((await SendAsync(w.Mcp.Host, HttpMethod.Post, $"/api/backup/runs/{run}/cancel", new { }, w.Bearer)).IsSuccessStatusCode);
        var outcome = await ApprovedAsync(w, id);

        Assert.Equal(finishedFirst ? ("failed", "approval_target_changed") : ("succeeded", (string?)null), outcome);
        Assert.Equal("cancelled", (await RunStateAsync(w, run)).ToLowerInvariant());
        Assert.True(await CleanedUpAsync(w, run));
    }

    [Fact]
    public async Task Jobs_and_Runs_out_of_reach_answer_as_if_they_did_not_exist()
    {
        await using var w = await WorldAsync();
        var device = await DeviceAsync(w);
        var (job, revision) = await JobAsync(w, device, w.Folder);
        var run = await OpenRunAsync(w, device, job);
        var outside = await w.ClientAsync(oob: true, confirm: true, scope: w.Other);

        async Task<string> Refused(string tool, Guid id) => Raw(await outside.CallToolAsync(tool, tool == "cancel_backup_run"
            ? new Dictionary<string, object?> { ["runId"] = id }
            : tool == "delete_backup_job"
                ? new Dictionary<string, object?> { ["jobId"] = id }
                : new Dictionary<string, object?> { ["jobId"] = id, ["revision"] = revision }));

        foreach (var (tool, id, code) in new[] { ("update_backup_job", job, "job_not_found"), ("delete_backup_job", job, "job_not_found"), ("cancel_backup_run", run, "run_not_found") })
        {
            var mine = await Refused(tool, id);
            Assert.Contains(code, mine);
            Assert.Equal(await Refused(tool, Guid.NewGuid()), mine);
        }
        Assert.Equal(0, await w.RequestsAsync());
    }
}
