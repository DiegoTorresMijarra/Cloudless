using System.Net;
using DeviceCloud.Agent.Pc.Core.Scheduling;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>The poller against the in-process server: ETag and the run-now of the PWA (issue 0200).</summary>
public sealed class JobsPollerServerTests(IdentityDatabaseFixture db) : IClassFixture<IdentityDatabaseFixture>, IAsyncLifetime
{
    private static readonly Uri Server = new("https://localhost");

    private readonly StateFolder _folder = new();
    private OidcTestHost _host = null!;

    public async Task InitializeAsync()
    {
        var database = $"agentjobs_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(db.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        _host = await OidcTestHost.StartAsync(db.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        await _host.DropDatabaseAsync();
        NpgsqlConnection.ClearAllPools();
        _folder.Dispose();
    }

    [Fact]
    public async Task The_copy_follows_the_server_and_a_run_now_arrives_as_run_requested()
    {
        var lucia = (await SeedUserAsync(_host, "lucia", GlobalRole.User)).Value;
        await using (var scope = _host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, CancellationToken.None);
        await SeedUserAsync(_host, "root", GlobalRole.Superadmin);
        var session = await LoginAsync(_host, "lucia");
        var admin = await LoginAsync(_host, "root");
        using var link = await SendAsync(_host, HttpMethod.Post, "/api/devices/link-codes", null, session);
        var code = (await JsonAsync(link)).GetProperty("code").GetString()!;
        using var channel = new DeviceCloudChannel(
            new DeviceCloudClientOptions([Server], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null),
            new MemoryCredentials(), null, null, _host.Factory.Server.CreateHandler(), null);
        var linked = await channel.Session.LinkAsync(Server, code, "Portatil", "linux", CancellationToken.None);

        using var space = await SendAsync(_host, HttpMethod.Post, "/api/spaces", new { name = "Copias", ownerUserId = lucia }, admin);
        var folder = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid();
        using var created = await SendAsync(_host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = linked.DeviceId, name = "Fotos", targetFolderId = folder,
            sources = new[] { new { name = "Fotos", clientPath = "/home/lucia/Fotos" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, session);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jobId = (await JsonAsync(created)).GetProperty("id").GetGuid();

        await using var store = await _folder.OpenAsync();
        var poller = new JobsPoller(new BackupProtocolClient(channel), store, TimeProvider.System);
        Assert.Equal(PollResult.Updated, await poller.PollAsync());
        Assert.Equal(PollResult.NotModified, await poller.PollAsync());
        Assert.Contains("\"runRequested\":false", Assert.Single(await store.GetJobCopiesAsync()).Json);

        using var runNow = await SendAsync(_host, HttpMethod.Post, $"/api/backup/jobs/{jobId}/run-now", null, session);
        Assert.Equal(HttpStatusCode.Accepted, runNow.StatusCode);
        Assert.Equal(PollResult.Updated, await poller.PollAsync());
        Assert.Contains("\"runRequested\":true", Assert.Single(await store.GetJobCopiesAsync()).Json);
    }

    private sealed class MemoryCredentials : ICredentialSink
    {
        private DeviceCredential? _value;

        public Task<DeviceCredential?> LoadAsync(CancellationToken ct) => Task.FromResult(_value);

        public Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct)
        {
            _value = credential;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken ct)
        {
            _value = null;
            return Task.CompletedTask;
        }
    }
}
