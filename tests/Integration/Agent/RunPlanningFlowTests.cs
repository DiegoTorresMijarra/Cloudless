using System.Net;
using System.Text;
using DeviceCloud.Agent.Pc.Core.Backup;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using DeviceCloud.Client;
using DeviceCloud.Contract.Tests.Agent.Fakes;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0198, integration layer: planning and closing against the server in process, with a real state database.</summary>
public sealed class RunPlanningFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Folder = "/mnt/disk/docs";
    private static readonly Uri Server = new("https://localhost");
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed class Sink : ICredentialSink
    {
        private DeviceCredential? _stored;
        public Task<DeviceCredential?> LoadAsync(CancellationToken ct) => Task.FromResult(_stored);
        public Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct) { _stored = credential; return Task.CompletedTask; }
        public Task ClearAsync(CancellationToken ct) { _stored = null; return Task.CompletedTask; }
    }

    /// <summary>Records the batches; can drop the response of one or let the process die before sending it.</summary>
    private sealed class Proxy(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public readonly List<string> Batches = [];
        public int? DropResponseOf;
        public int? DieAt;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/manifest", StringComparison.Ordinal) || request.Method != HttpMethod.Post)
                return await base.SendAsync(request, cancellationToken);

            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var number = Batches.Count + 1;
            if (DieAt == number)
                throw new InvalidOperationException("The process dies here.");
            Batches.Add(body);
            var response = await base.SendAsync(request, cancellationToken);
            if (DropResponseOf == number)
            {
                DropResponseOf = null;
                throw new HttpRequestException("Response lost.");
            }

            return response;
        }
    }

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Proxy Proxy { get; init; }
        public required DeviceCloudChannel Channel { get; init; }
        public readonly InMemoryFileSystem Files = new();
        public readonly string StateFolder = Directory.CreateTempSubdirectory("run-flow-").FullName;

        public BackupProtocolClient Backup => new(Channel);

        public async ValueTask DisposeAsync()
        {
            Channel.Dispose();
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
            Directory.Delete(StateFolder, recursive: true);
        }

        public async Task<(PlanningResult Result, AgentJob Job)> RunAsync()
        {
            var jobs = (await Backup.GetJobsAsync(null, Ct)).Value!;
            var job = Assert.Single(jobs.Jobs);
            var limits = (await Backup.GetProtocolAsync(Ct)).Limits with { BatchMaxEntries = 2 };
            await using var state = await SqliteAgentStateStore.OpenOwnerAsync(new LocalPath(StateFolder), null);
            var coordinator = new RunCoordinator(Backup, state, Files, new FakeProcessEnvironment(), TimeProvider.System);
            return (await coordinator.RunAsync(job, limits, RunTrigger.Manual, Ct), job);
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"runflow_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, Ct);

        var pwa = await LoginAsync(host, "lucia");
        var admin2 = await LoginAsync(host, "root");
        var code = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, pwa);
        var proxy = new Proxy(host.Factory.Server.CreateHandler());
        var channel = new DeviceCloudChannel(new DeviceCloudClientOptions([Server], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null),
            new Sink(), null, null, proxy, null);
        var linked = await channel.Session.LinkAsync(Server, (await JsonAsync(code)).GetProperty("code").GetString()!, "Portátil", "linux", Ct);
        var space = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Docs", ownerUserId = lucia }, admin2);
        Assert.Equal(HttpStatusCode.Created, space.StatusCode);
        var job = await SendAsync(host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = linked.DeviceId, name = "Docs", targetFolderId = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid(),
            sources = new[] { new { name = "Docs", clientPath = Folder } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "propagate",
        }, pwa);
        Assert.Equal(HttpStatusCode.Created, job.StatusCode);

        var world = new World { Host = host, Proxy = proxy, Channel = channel };
        world.Files.AddDirectory(new LocalPath(Folder));
        for (var i = 0; i < 5; i++)
            world.Files.WriteFile(new LocalPath($"{Folder}/f{i}.txt"), Encoding.UTF8.GetBytes($"content {i}"));
        return world;
    }

    [Fact]
    public async Task A_lost_batch_response_is_answered_again_and_the_plan_closes()
    {
        await using var w = await StartAsync();
        w.Proxy.DropResponseOf = 2;

        var (result, _) = await w.RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Equal(4, w.Proxy.Batches.Count);
        Assert.Equal(w.Proxy.Batches[1], w.Proxy.Batches[2]);
    }

    [Fact]
    public async Task After_dying_between_batches_only_the_missing_one_is_sent()
    {
        await using var w = await StartAsync();
        w.Proxy.DieAt = 3;
        await Assert.ThrowsAsync<InvalidOperationException>(w.RunAsync);
        w.Proxy.DieAt = null;

        var (result, _) = await w.RunAsync();

        Assert.Equal(PlanningStatus.ReadyToUpload, result.Status);
        Assert.Equal(3, w.Proxy.Batches.Count);
    }
}
