using System.Net;
using System.Security.Cryptography;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Client;

/// <summary>Issue 0189, integration layer: the protocol and restore clients against the server in process, with real Device sessions.</summary>
public sealed class BackupProtocolClientFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly Uri Server = new("https://localhost");
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset Mtime = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed class Sink : ICredentialSink
    {
        private DeviceCredential? _stored;
        public Task<DeviceCredential?> LoadAsync(CancellationToken ct) => Task.FromResult(_stored);
        public Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct) { _stored = credential; return Task.CompletedTask; }
        public Task ClearAsync(CancellationToken ct) { _stored = null; return Task.CompletedTask; }
    }

    /// <summary>The test proxy: records the requests and can cut the next content download after some bytes.</summary>
    private sealed class Proxy(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public readonly List<(string Path, string? Range, string? Protocol)> Seen = [];
        public int? CutContentAt;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Seen)
                Seen.Add((path, request.Headers.Range?.ToString(),
                    request.Headers.TryGetValues(ProtocolHeaders.Protocol, out var values) ? string.Join(",", values) : null));
            var response = await base.SendAsync(request, cancellationToken);
            if (path.Contains("/content/", StringComparison.Ordinal) && CutContentAt is { } at)
            {
                CutContentAt = null;
                var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                var cut = new StreamContent(new CutStream(bytes[..at]));
                foreach (var header in response.Content.Headers.Where(h => h.Key != "Content-Length"))
                    cut.Headers.TryAddWithoutValidation(header.Key, header.Value);
                response.Content = cut;
            }
            return response;
        }
    }

    /// <summary>Gives its bytes and then fails as a connection that drops.</summary>
    private sealed class CutStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override int Read(Span<byte> buffer) =>
            Position < Length ? base.Read(buffer) : throw new IOException("Connection reset.");

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer.AsSpan(offset, count)));
    }

    private sealed record Device(Guid Id, DeviceCloudChannel Channel, Proxy Proxy, Guid JobId, Guid Root)
    {
        public BackupProtocolClient Backup => new(Channel);
    }

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required string Database { get; init; }
        public required Guid Lucia { get; init; }
        public Device Portatil { get; set; } = null!;
        public Device Movil { get; set; } = null!;

        public async ValueTask DisposeAsync()
        {
            Portatil?.Channel.Dispose();
            Movil?.Channel.Dispose();
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"clientprotocol_{Guid.NewGuid():N}";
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
        await InScopeAsync(host, sp => sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, Ct));
        var world = new World { Host = host, Database = fixture.ConnectionStringFor(database), Lucia = lucia };
        world.Portatil = await DeviceAsync(world, "Portátil");
        world.Movil = await DeviceAsync(world, "Móvil");
        return world;
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    /// <summary>A linked Device with a Job on a shared Space of its own, with one Source named <c>Docs</c>.</summary>
    private static async Task<Device> DeviceAsync(World w, string name)
    {
        var pwa = await LoginAsync(w.Host, "lucia");
        var admin = await LoginAsync(w.Host, "root");
        var code = await SendAsync(w.Host, HttpMethod.Post, "/api/devices/link-codes", null, pwa);
        var proxy = new Proxy(w.Host.Factory.Server.CreateHandler());
        var channel = new DeviceCloudChannel(new DeviceCloudClientOptions([Server], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null),
            new Sink(), null, null, proxy, null);
        var linked = await channel.Session.LinkAsync(Server, (await JsonAsync(code)).GetProperty("code").GetString()!, name, "linux", Ct);

        var space = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = w.Lucia }, admin);
        Assert.Equal(HttpStatusCode.Created, space.StatusCode);
        var spaceRoot = (await JsonAsync(space)).GetProperty("rootNodeId").GetGuid();
        var job = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = linked.DeviceId, name, targetFolderId = spaceRoot,
            sources = new[] { new { name = "Docs", clientPath = "/home/lucia/Docs" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, pwa);
        Assert.Equal(HttpStatusCode.Created, job.StatusCode);
        var jobId = (await JsonAsync(job)).GetProperty("id").GetGuid();
        var root = await InScopeAsync(w.Host, async sp =>
        {
            var storage = sp.GetRequiredService<IStorageQueries>();
            foreach (var candidate in await sp.GetRequiredService<INodeRepository>().ListDeviceRootIdsAsync(new DeviceCloud.Storage.Domain.DeviceId(linked.DeviceId), Ct))
                if (await storage.IsInSubtreeAsync(candidate.Value, [spaceRoot], Ct)) return candidate.Value;
            throw new InvalidOperationException("The Job created no DeviceRoot in the Space.");
        });
        return new Device(linked.DeviceId, channel, proxy, jobId, root);
    }

    /// <summary>Commits a File under the <c>Docs</c> Source of the Device.</summary>
    private static async Task<(Guid NodeId, Guid VersionId, string Hash)> CommitAsync(World w, Device device, string name, byte[] content)
    {
        var principal = new CurrentPrincipal(PrincipalType.User, w.Lucia, w.Lucia, DeviceCloud.Identity.Contracts.GlobalRole.User, null,
            Guid.NewGuid(), SessionKind.Pwa);
        var docs = await InScopeAsync(w.Host, sp => sp.GetRequiredService<NodeUseCases>().CreateFolderAsync(principal, device.Root, "Docs", null, Ct));
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, Ct);
        var result = Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(principal,
            new CommitVersionRequest(docs.Id, name, hash, content.Length, Mtime, null), Ct));
        return (result.NodeId, result.VersionId, "sha256:" + hash);
    }

    private static ManifestBatchRequest Batch(string path, long size, string hash) =>
        new(Guid.NewGuid(), [new ManifestFileEntry("Docs", path, size, "2026-11-01T00:00:00.000Z", hash)], []);

    // Escenario: ejecucion completa
    [Fact]
    public async Task A_Run_with_a_file_the_server_already_has_completes_without_uploads()
    {
        await using var w = await StartAsync();
        var content = "contenido"u8.ToArray();
        var file = await CommitAsync(w, w.Portatil, "a.txt", content);
        var backup = w.Portatil.Backup;

        var protocol = await backup.GetProtocolAsync(Ct);
        var run = await backup.OpenRunAsync(new OpenRunRequest(w.Portatil.JobId, RunTrigger.Manual), Ct);
        var batch = await backup.SubmitBatchAsync(run.Id, Batch("a.txt", content.Length, file.Hash), Ct);
        var closed = await backup.ClosePlanAsync(run.Id, new ClosePlanRequest(1, 1, 0), Ct);
        var pending = new List<PendingUploadDto>();
        await foreach (var item in backup.ListPendingUploadsAsync(run.Id, Ct))
            pending.Add(item);
        var report = await backup.CompleteAsync(run.Id, new CompleteRunRequest([]), Ct);

        Assert.Equal(1, protocol.Current);
        Assert.Equal("unchanged", Assert.Single(batch.Entries).Result);
        Assert.Equal(0, Assert.IsType<ClosePlanOutcome.Uploading>(closed).PendingUploads);
        Assert.Empty(pending);
        Assert.Equal((RunState.Completed, 1, 0), (report.State, report.Stats.Unchanged, report.Stats.Uploaded));
        Assert.Equal(RunState.Completed, (await backup.GetRunAsync(run.Id, Ct)).State);
    }

    // Escenario: Jobs sin cambios
    [Fact]
    public async Task Jobs_with_the_previous_ETag_are_not_modified()
    {
        await using var w = await StartAsync();

        var first = await w.Portatil.Backup.GetJobsAsync(null, Ct);
        var second = await w.Portatil.Backup.GetJobsAsync(first.ETag, Ct);

        Assert.Equal(w.Portatil.JobId, Assert.Single(first.Value!.Jobs).Id);
        Assert.True(second.NotModified);
        Assert.Null(second.Value);
    }

    // Escenario: cuota insuficiente al cerrar
    [Fact]
    public async Task Closing_without_quota_returns_the_missing_bytes_of_each_scope()
    {
        await using var w = await StartAsync();
        await using (var connection = new NpgsqlConnection(w.Database))
        {
            await connection.OpenAsync();
            await using var quota = new NpgsqlCommand(
                $"INSERT INTO storage.user_quotas (\"UserId\", \"QuotaBytes\") VALUES ('{w.Lucia}', 1000) ON CONFLICT (\"UserId\") DO UPDATE SET \"QuotaBytes\" = 1000", connection);
            await quota.ExecuteNonQueryAsync();
        }
        var backup = w.Portatil.Backup;
        var run = await backup.OpenRunAsync(new OpenRunRequest(w.Portatil.JobId, RunTrigger.Manual), Ct);
        await backup.SubmitBatchAsync(run.Id, Batch("big.bin", 5_000, "sha256:" + new string('a', 64)), Ct);

        var closed = await backup.ClosePlanAsync(run.Id, new ClosePlanRequest(1, 1, 0), Ct);

        var scopes = Assert.IsType<ClosePlanOutcome.QuotaExceeded>(closed).Scopes;
        Assert.NotEmpty(scopes);
        Assert.All(scopes, s => Assert.True(s.MissingBytes > 0));
    }

    // Escenario: Run de otro Dispositivo
    [Fact]
    public async Task The_Run_of_another_Device_is_run_not_found()
    {
        await using var w = await StartAsync();
        var run = await w.Movil.Backup.OpenRunAsync(new OpenRunRequest(w.Movil.JobId, RunTrigger.Manual), Ct);
        Assert.NotNull(run);

        var error = await Assert.ThrowsAsync<ProtocolException>(() => w.Portatil.Backup.GetRunAsync(run.Id, Ct));

        Assert.Equal((HttpStatusCode.NotFound, "run_not_found"), (error.Status, error.Code));
    }

    // Escenario: contenido de otro Dispositivo
    [Fact]
    public async Task The_content_of_a_Version_of_another_Device_is_version_not_found()
    {
        await using var w = await StartAsync();
        var file = await CommitAsync(w, w.Movil, "m.txt", "movil"u8.ToArray());

        var error = await Assert.ThrowsAsync<ProtocolException>(() => new RestoreClient(w.Portatil.Channel).OpenContentAsync(file.VersionId, 0, Ct));

        Assert.Equal((HttpStatusCode.NotFound, "version_not_found"), (error.Status, error.Code));
    }

    // Escenario: la restauracion no comparte presupuesto
    [Fact]
    public async Task A_hundred_downloads_and_the_listings_all_carry_the_protocol_header()
    {
        await using var w = await StartAsync();
        var content = "uno"u8.ToArray();
        var file = await CommitAsync(w, w.Portatil, "a.txt", content);
        var restore = new RestoreClient(w.Portatil.Channel);
        await w.Portatil.Backup.GetProtocolAsync(Ct);

        var roots = await restore.ListRootsAsync(Ct);
        var listing = Task.Run(async () =>
        {
            var names = new List<string>();
            await foreach (var item in restore.ListAsync(new RestoreListingRequest(w.Portatil.Root, Recursive: true, Limit: 1), Ct))
                names.Add(item.RelativePath);
            return names;
        });
        for (var i = 0; i < 100; i++)
        {
            await using var stream = await restore.OpenContentAsync(file.VersionId, 0, Ct);
            var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            Assert.Equal(content, copy.ToArray());
        }

        Assert.Equal(w.Portatil.Root, Assert.Single(roots).NodeId);
        Assert.Equal(["Docs", "Docs/a.txt"], (await listing).Order());
        Assert.Equal(file.VersionId, Assert.Single(await restore.ListVersionsAsync(file.NodeId, Ct)).VersionId);
        Assert.Equal(100, w.Portatil.Proxy.Seen.Count(r => r.Path.Contains("/content/")));
        Assert.All(w.Portatil.Proxy.Seen.Where(r => r.Path.StartsWith("/api/backup/", StringComparison.Ordinal)),
            r => Assert.Equal("1", r.Protocol));
    }

    // Escenario: descarga reanudada
    [Fact]
    public async Task A_download_cut_at_byte_1000_resumes_with_Range_and_gives_the_whole_content()
    {
        await using var w = await StartAsync();
        var content = RandomNumberGenerator.GetBytes(4_000);
        var file = await CommitAsync(w, w.Portatil, "r.bin", content);
        var restore = new RestoreClient(w.Portatil.Channel);
        w.Portatil.Proxy.CutContentAt = 1000;
        var copy = new MemoryStream();

        await using (var stream = await restore.OpenContentAsync(file.VersionId, 0, Ct))
            await Assert.ThrowsAnyAsync<IOException>(() => stream.CopyToAsync(copy));
        Assert.Equal(1000, copy.Length);
        await using (var rest = await restore.OpenContentAsync(file.VersionId, copy.Length, Ct))
            await rest.CopyToAsync(copy);

        Assert.Equal(content, copy.ToArray());
        Assert.Equal("bytes=1000-", w.Portatil.Proxy.Seen.Last(r => r.Path.Contains("/content/")).Range);
    }
}
