using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Background;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Agent.V1;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Agent;

/// <summary>Issue 0206: the background process against a server with a test catalogue of the agent packages.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class AgentUpdatesTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const string Package = "devicecloud-agent_1.5.0_amd64.deb";

    private sealed class World : IAsyncDisposable
    {
        private volatile bool _refuses;

        public required OidcTestHost Host { get; init; }
        public required DirectoryInfo Packages { get; init; }
        public BackgroundAgentTests.Front Front { get; private set; } = null!;
        public BackgroundAgentTests.Device Device { get; } = new();
        public ConcurrentQueue<string> Requests { get; } = new();

        /// <summary>Plays a server that no longer takes protocol 1: the real one cannot be configured so.</summary>
        public bool Refuses { get => _refuses; set => _refuses = value; }

        public int Asked(string fragment) => Requests.Count(p => p.Contains(fragment, StringComparison.Ordinal));

        public async Task StartFrontAsync() => Front = await BackgroundAgentTests.Front.StartAsync(Host, async context =>
        {
            var path = context.Request.Path.Value!;
            Requests.Enqueue(path);
            if (!Refuses)
                return false;
            if (path.StartsWith("/api/backup/", StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                await context.Response.WriteAsJsonAsync(
                    new ProtocolUnsupportedProblem("protocol_unsupported", 2, 2), ProtocolJson.Options, context.RequestAborted);
                return true;
            }

            if (path != "/api/agent-releases")
                return false;
            await context.Response.WriteAsJsonAsync(
                new AgentReleaseCatalog("1.5.0", null, new(2, 2), [], null), ProtocolJson.Options, context.RequestAborted);
            return true;
        });

        public async ValueTask DisposeAsync()
        {
            await Front.DisposeAsync();
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
            Packages.Delete(recursive: true);
            Device.Dispose();
        }
    }

    /// <summary>A server with release 1.5.0, and a Device linked to it that has one Job.</summary>
    private async Task<World> StartAsync()
    {
        var packages = Directory.CreateTempSubdirectory("agent-packages-");
        var content = new byte[100];
        await File.WriteAllBytesAsync(Path.Combine(packages.FullName, Package), content);
        await File.WriteAllTextAsync(Path.Combine(packages.FullName, Package + ".minisig"), "signature");
        await File.WriteAllTextAsync(Path.Combine(packages.FullName, "release-manifest.json"), JsonSerializer.Serialize(new
        {
            version = "1.5.0",
            publishedAt = "2026-11-20T10:00:00Z",
            protocol = new { current = 1, minimum = 1 },
            packages = new[]
            {
                new
                {
                    product = "devicecloud-agent-pc", os = "linux", arch = "x64", kind = "deb", fileName = Package, size = content.Length,
                    sha256 = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content)), signatureFileName = Package + ".minisig",
                },
            },
        }));

        var database = $"agentupd_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string>
            {
                ["Identity:RateLimitPerMinute"] = "1000",
                ["Agent:PackagesPath"] = packages.FullName,
                ["Agent:SigningPublicKey"] = "RWQtestkey",
            });
        var world = new World { Host = host, Packages = packages };
        await world.StartFrontAsync();

        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, Ct);
        var pwa = await LoginAsync(host, "lucia");
        var root = await LoginAsync(host, "root");
        var code = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, pwa);
        var sink = new BackgroundAgentTests.Sink();
        using var channel = new DeviceCloudChannel(
            new DeviceCloudClientOptions([world.Front.Url], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null), sink);
        var linked = await channel.Session.LinkAsync(
            world.Front.Url, (await JsonAsync(code)).GetProperty("code").GetString()!, "Portátil", "linux", Ct);
        var space = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Docs", ownerUserId = lucia }, root);
        var job = await SendAsync(host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = linked.DeviceId, name = "Fotos", targetFolderId = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid(),
            sources = new[] { new { name = "Fotos", clientPath = world.Device.Source } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "propagate",
        }, pwa);
        Assert.True(job.IsSuccessStatusCode);
        await world.Device.SaveCredentialAsync(world.Front.Url, sink.Stored!.RefreshToken, sink.Stored.DeviceId);
        world.Requests.Clear();
        return world;
    }

    private static async Task<IReadOnlyList<StatusNote>> NotesAsync(BackgroundAgentTests.Device device)
    {
        if (!File.Exists(Path.Combine(device.Paths.State.Value, "state.db")))
            return [];
        await using var state = await device.ClientStateAsync();
        return await state.GetStatusNotesAsync(Ct);
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Timed out waiting for {what}.");
            await Task.Delay(100);
        }
    }

    private static Task UntilAsync(Func<bool> condition, string what) => UntilAsync(() => Task.FromResult(condition()), what);

    private static async Task StopAsync(CancellationTokenSource stop, Task<BackgroundExit> running)
    {
        await stop.CancelAsync();
        Assert.Equal(BackgroundExit.Stopped, await running.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_newer_version_is_announced_and_nothing_is_downloaded()
    {
        await using var world = await StartAsync();
        using var stop = new CancellationTokenSource();

        var running = world.Device.Agent(updateCheck: TimeSpan.FromMilliseconds(300)).RunAsync(stop.Token);

        await UntilAsync(() => world.Asked("/api/agent-releases") >= 3, "several looks at the catalogue");
        var note = Assert.Single(await NotesAsync(world.Device), n => n.Key == "updateAvailable");
        Assert.Contains("\"1.5.0\"", note.Json, StringComparison.Ordinal);
        lock (world.Device.Log)
            Assert.Single(world.Device.Log, l => l.Contains("Hay una versión nueva (1.5.0)", StringComparison.Ordinal));
        Assert.Equal(0, world.Asked("/api/agent-releases/packages"));
        await StopAsync(stop, running);
    }

    [Fact]
    public async Task A_refused_protocol_stops_the_synchronisation_until_the_server_takes_it_again()
    {
        await using var world = await StartAsync();
        world.Refuses = true;
        using var stop = new CancellationTokenSource();

        var running = world.Device.Agent(updateCheck: TimeSpan.FromMilliseconds(300)).RunAsync(stop.Token);

        await UntilAsync(() => world.Asked("/api/agent-releases") >= 4, "the catalogue to be asked alone");
        Assert.Equal(1, world.Asked("/api/backup/"));
        var note = Assert.Single(await NotesAsync(world.Device), n => n.Key == "protocolUnsupported");
        Assert.Contains("\"minimum\":2", note.Json, StringComparison.Ordinal);

        world.Refuses = false;

        await UntilAsync(async () => (await NotesAsync(world.Device)).All(n => n.Key != "protocolUnsupported"), "the recovery");
        await using var state = await world.Device.ClientStateAsync();
        await UntilAsync(async () => (await state.GetJobCopiesAsync(Ct)).Count == 1, "the Jobs");
        await StopAsync(stop, running);
    }
}
