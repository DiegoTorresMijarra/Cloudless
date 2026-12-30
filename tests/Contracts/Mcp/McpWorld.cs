using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Agent.E2E;

namespace DeviceCloud.Contract.Tests.Mcp;

using Api = DeviceCloud.Agent.E2E.Api;

/// <summary>What a test needs inside the personal Space of one person, made through MCP and the REST API.</summary>
internal static class McpWorld
{
    public static async Task<(Guid Node, Guid Version)> WriteAsync(McpSession ai, Guid parent, string name, string content, string onConflict = "fail")
    {
        var written = await ai.OkAsync("write_file", new { parentId = parent, name, content, encoding = "utf8", onConflict });
        return (written.GetProperty("nodeId").GetGuid(), written.GetProperty("versionId").GetGuid());
    }

    public static async Task TrashAsync(Api user, Guid node)
    {
        var response = await user.Http.DeleteAsync($"/api/nodes/{node}");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    public static async Task<(Guid Id, string Token)> DeviceAsync(Api user, string url, string name)
    {
        var code = (await user.PostAsync("/api/devices/link-codes")).GetProperty("code").GetString()!;
        using var http = new HttpClient();
        var linked = await http.PostAsync($"{url}/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:devicecloud:params:oauth:grant-type:device_link_code", ["client_id"] = "devicecloud-agent",
            ["scope"] = "offline_access dc.api", ["link_code"] = code, ["device_name"] = name, ["platform"] = "linux",
        }));
        var body = await linked.Content.ReadAsStringAsync();
        Assert.True(linked.IsSuccessStatusCode, body);
        var json = JsonDocument.Parse(body).RootElement;
        return (json.GetProperty("device_id").GetGuid(), json.GetProperty("access_token").GetString()!);
    }

    /// <summary>Opens the Run as the agent of the Device does; no MCP tool returns a Run identifier before it exists.</summary>
    public static async Task<Guid> OpenRunAsync(string url, string deviceToken, Guid job)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", deviceToken);
        http.DefaultRequestHeaders.Add("DeviceCloud-Protocol", "1");
        var response = await http.PostAsJsonAsync($"{url}/api/backup/runs", new { jobId = job, trigger = "manual" });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {body}");
        var json = JsonDocument.Parse(body).RootElement;
        return (json.TryGetProperty("runId", out var id) ? id : json.GetProperty("id")).GetGuid();
    }

    public static object Schedule => new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid" };

    public static async Task<(Guid Id, int Revision)> JobAsync(Api user, Guid device, Guid target, string name)
    {
        var job = await user.PostAsync("/api/backup/jobs", new
        {
            deviceId = device, name, targetFolderId = target, sources = new[] { new { name = "fotos", clientPath = "/home/ana/fotos" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        });
        return (job.GetProperty("id").GetGuid(), job.GetProperty("revision").GetInt32());
    }

    /// <summary>Approves as the person does in the PWA: detail, reauthentication when asked and the hashes she saw.</summary>
    public static async Task<JsonElement> ApproveAsync(Api user, string approvalId)
    {
        var detail = await user.GetAsync($"/api/approvals/{approvalId}");
        string? proof = null;
        if (detail.GetProperty("requiresReauthentication").GetBoolean())
        {
            proof = (await user.PostAsync("/api/auth/reauthenticate",
                new { password = ServerStack.Password, purpose = "approval", targetId = approvalId })).GetProperty("reauthProof").GetString();
        }

        return await DecideAsync(user, approvalId, "approve", detail, JsonContent.Create(new
        {
            paramsHash = detail.GetProperty("paramsHash").GetString(), viewHash = detail.GetProperty("viewHash").GetString(), reauthProof = proof,
        }));
    }

    public static async Task RejectAsync(Api user, string approvalId) =>
        await DecideAsync(user, approvalId, "reject", await user.GetAsync($"/api/approvals/{approvalId}"), null);

    private static async Task<JsonElement> DecideAsync(Api user, string approvalId, string decision, JsonElement detail, HttpContent? body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/approvals/{approvalId}/{decision}") { Content = body };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{detail.GetProperty("version")}\"");
        var response = await user.Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{decision}: {(int)response.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }
}
