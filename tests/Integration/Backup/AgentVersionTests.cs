using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using LogCapture = DeviceCloud.Integration.Tests.Identity.CapturingLoggerProvider;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0180 (backup.md 15.2), integration: the agent header in the Device backup state, its reads and the 426 note.</summary>
[Trait("Category", "Integration")]
public sealed class AgentVersionTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Windows142 = "devicecloud-agent-pc/1.4.2 (windows; x64)";

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required LogCapture Logs { get; init; }
        public required string Pwa { get; init; }
        public required Guid DeviceId { get; init; }
        public required string Device { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"agentver_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var logs = new LogCapture();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, logProvider: logs,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var device = Guid.NewGuid();
        return new World
        {
            Host = host, Logs = logs, Pwa = await LoginAsync(host, "lucia"), DeviceId = device,
            Device = await host.MintAsync("device", userId: lucia, deviceId: device),
        };
    }

    private static async Task<HttpResponseMessage> JobsAsync(World w, string? agent, string protocol = "1")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/backup/device/jobs");
        request.Headers.Authorization = new("Bearer", w.Device);
        request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", protocol);
        if (agent is not null) request.Headers.TryAddWithoutValidation("DeviceCloud-Agent", agent);
        return await w.Host.SecureClient().SendAsync(request);
    }

    private static async Task<JsonElement> StatusAsync(World w)
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/devices/{w.DeviceId}/status", null, w.Pwa);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static void AssertAgent(JsonElement status, string version, string os, string arch)
    {
        var agent = status.GetProperty("agent");
        Assert.Equal(JsonValueKind.Object, agent.ValueKind);
        Assert.Equal("devicecloud-agent-pc", agent.GetProperty("product").GetString());
        Assert.Equal(version, agent.GetProperty("version").GetString());
        Assert.Equal(os, agent.GetProperty("os").GetString());
        Assert.Equal(arch, agent.GetProperty("arch").GetString());
        Assert.Equal(JsonValueKind.String, agent.GetProperty("reportedAt").ValueKind);
    }

    [Fact]
    public async Task The_status_shows_the_version_the_Device_reports()
    {
        await using var w = await StartAsync();

        Assert.Equal(HttpStatusCode.OK, (await JobsAsync(w, Windows142)).StatusCode);

        var status = await StatusAsync(w);
        AssertAgent(status, "1.4.2", "windows", "x64");
        Assert.Equal(JsonValueKind.Null, status.GetProperty("protocolRejectedAt").ValueKind);
    }

    [Fact]
    public async Task A_new_version_is_recorded_without_waiting_for_the_contact_throttle()
    {
        await using var w = await StartAsync();
        await JobsAsync(w, Windows142);
        var first = await StatusAsync(w);

        await JobsAsync(w, Windows142);
        Assert.Equal(first.GetProperty("lastContactAt").GetString(), (await StatusAsync(w)).GetProperty("lastContactAt").GetString());

        await JobsAsync(w, "devicecloud-agent-pc/1.5.0 (windows; x64)");
        AssertAgent(await StatusAsync(w), "1.5.0", "windows", "x64");
    }

    [Fact]
    public async Task A_malformed_header_is_ignored_and_warned_about_once()
    {
        await using var w = await StartAsync();
        await JobsAsync(w, Windows142);
        var without = await JobsAsync(w, null);

        var malformed = await JobsAsync(w, "foo bar");
        await JobsAsync(w, "foo bar");

        Assert.Equal(without.StatusCode, malformed.StatusCode);
        // The body carries the server time; the ETag covers everything else.
        Assert.Equal(without.Headers.ETag, malformed.Headers.ETag);
        AssertAgent(await StatusAsync(w), "1.4.2", "windows", "x64");
        Assert.Single(w.Logs.Messages, m => m.Contains("malformed DeviceCloud-Agent"));
    }

    [Fact]
    public async Task A_426_is_noted_with_the_agent_of_the_rejected_request()
    {
        await using var w = await StartAsync();

        var response = await JobsAsync(w, Windows142, protocol: "7");

        Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
        Assert.Equal("protocol_unsupported", (await JsonAsync(response)).GetProperty("code").GetString());
        var status = await StatusAsync(w);
        AssertAgent(status, "1.4.2", "windows", "x64");
        Assert.Equal(JsonValueKind.String, status.GetProperty("protocolRejectedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, status.GetProperty("lastContactAt").ValueKind);

        // At most one write a minute.
        await JobsAsync(w, "devicecloud-agent-pc/1.5.0 (windows; x64)", protocol: "7");
        var again = await StatusAsync(w);
        AssertAgent(again, "1.4.2", "windows", "x64");
        Assert.Equal(status.GetProperty("protocolRejectedAt").GetString(), again.GetProperty("protocolRejectedAt").GetString());
    }

    [Fact]
    public async Task The_health_panel_shows_the_version_and_the_rejection_of_each_Device()
    {
        await using var w = await StartAsync();
        await JobsAsync(w, Windows142);
        await JobsAsync(w, Windows142, protocol: "7");
        await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);

        var response = await SendAsync(w.Host, HttpMethod.Get, "/api/admin/health/backup", null, await LoginAsync(w.Host, "root"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var device = Assert.Single((await JsonAsync(response)).GetProperty("devices").EnumerateArray(), d => d.GetProperty("deviceId").GetGuid() == w.DeviceId);
        AssertAgent(device, "1.4.2", "windows", "x64");
        Assert.Equal("1.4.2", device.GetProperty("agentVersion").GetString());
        Assert.Equal(JsonValueKind.String, device.GetProperty("protocolRejectedAt").ValueKind);
    }

    [Fact]
    public async Task A_user_who_cannot_see_the_Device_gets_device_not_found_and_is_audited()
    {
        await using var w = await StartAsync();
        await JobsAsync(w, Windows142);
        await SeedUserAsync(w.Host, "pedro", IdentityRole.User);

        var response = await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/devices/{w.DeviceId}/status", null, await LoginAsync(w.Host, "pedro"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("device_not_found", (await JsonAsync(response)).GetProperty("code").GetString());
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var entry = Assert.Single(await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.Where(e => e.Action == "backup.access.denied").ToListAsync());
        Assert.Equal("Denied", entry.Outcome.ToString());
    }
}
