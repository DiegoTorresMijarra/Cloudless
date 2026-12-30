using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Adapters.BlobStore.FileSystem;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Imaging;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0066 against PostgreSQL and the file-system engine: the queue with its lease (N7), the generation, the registration of the thumbnails, the reads
/// and the garbage collector (storage.md 6.9, 6.10). The images are made here; nothing is downloaded.
/// </summary>
public sealed class ThumbnailIntegrationTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    private static readonly DateTimeOffset Start = TreeDriver.Now;

    private sealed class MovingClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Gate : IAuthorizationService
    {
        public bool Allow { get; set; } = true;

        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(Allow ? new AuthorizationDecision.Allowed(false) : new AuthorizationDecision.Denied(DenialReason.NotPermitted));
    }

    private sealed class Sink : IAuditLog, IStorageEventPublisher
    {
        public List<AuditRecord> Records { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            lock (Records)
                Records.Add(record);
            return Task.CompletedTask;
        }

        public Task PublishAsync(IStorageEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>The real generator, with a hook that runs while the image is being decoded (the point where N7 says nothing may be held).</summary>
    private sealed class SpyGenerator(IThumbnailGenerator inner) : IThumbnailGenerator
    {
        public Func<Task>? WhileGenerating { get; set; }

        public ImageFormat? Probe(ReadOnlySpan<byte> header) => inner.Probe(header);

        public async Task<ThumbnailResult> GenerateAsync(Stream source, ImageFormat format, ThumbnailSpec spec, CancellationToken ct)
        {
            var result = await inner.GenerateAsync(source, format, spec, ct);
            if (WhileGenerating is { } hook)
                await hook();
            return result;
        }
    }

    private sealed class NoIdentity : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => Task.FromResult<IdentityUserSummary?>(null);
        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Env(StorageTestDatabase db, MovingClock clock, FileSystemBlobStore store, Sink sink, Gate gate, SpyGenerator generator, string root) : IAsyncDisposable
    {
        public StorageTestDatabase Db { get; } = db;
        public MovingClock Clock { get; } = clock;
        public FileSystemBlobStore Store { get; } = store;
        public Sink Sink { get; } = sink;
        public Gate Gate { get; } = gate;
        public SpyGenerator Generator { get; } = generator;

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        public async Task<ThumbnailRunOutcome> RunAsync()
        {
            await using var scope = Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<ProcessThumbnails>().RunOnceAsync(CancellationToken.None);
        }

        public async Task<GarbageCollectionResult> CollectAsync()
        {
            await using var scope = Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<CollectGarbage>().ExecuteAsync(CancellationToken.None);
        }

        public Task<int> CountAsync(string table) => Db.ScalarAsync<int>($"SELECT count(*)::int FROM storage.{table}");

        public Task<string> StateAsync(string hash) =>
            Db.ScalarAsync<string>($"SELECT coalesce((SELECT \"State\" FROM storage.blobs WHERE \"Hash\" = '{hash}'), 'none')");

        public Task<int> ExecAsync(string sql) => Db.ScalarAsync<int>($"WITH u AS ({sql} RETURNING 1) SELECT count(*)::int FROM u");

        public async Task<IReadOnlyList<(string Size, string Thumb, int W, int H)>> ThumbnailsAsync(string source)
        {
            await using var connection = new Npgsql.NpgsqlConnection(Db.ConnectionString);
            await connection.OpenAsync();
            await using var command = new Npgsql.NpgsqlCommand(
                $"SELECT \"Size\", \"ThumbBlobHash\", \"Width\", \"Height\" FROM storage.thumbnails WHERE \"BlobHash\" = '{source}' ORDER BY \"Size\"", connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<(string, string, int, int)>();
            while (await reader.ReadAsync())
                rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3)));
            return rows;
        }

        public async Task<ThumbnailTask?> TaskAsync(string source)
        {
            await using var scope = Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<IThumbnailRepository>().GetTaskAsync(new BlobHash(source), CancellationToken.None);
        }
    }

    private async Task<Env> CreateAsync(bool heic = true)
    {
        var root = Path.Combine(Path.GetTempPath(), "thumb-" + Guid.NewGuid().ToString("N"));
        var clock = new MovingClock(Start);
        var store = new FileSystemBlobStore(root);
        var sink = new Sink();
        var gate = new Gate();
        var settings = new FixedSettings(new StorageSettingsSnapshot { Thumbnails = new ThumbnailSettings { HeicEnabled = heic } });
        var spy = new SpyGenerator(new ImageThumbnailGenerator(settings));
        var db = await fixture.CreateAsync(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            QueriesOverService.Register(services);
            services.AddSingleton<IAuthorizationService>(gate);
            services.AddSingleton<DeviceCloud.Authorization.Contracts.IAdministrationScope>(new AllowAllAdministrationScope());
            services.AddSingleton<IAuditLog>(sink);
            services.AddSingleton<IStorageEventPublisher>(sink);
            services.AddSingleton<IBlobStore>(store);
            services.AddSingleton<IIdentityQueries>(new NoIdentity());
            services.AddSingleton<IStorageSettings>(settings);
            services.AddSingleton<IThumbnailGenerator>(spy);
        });
        return new Env(db, clock, store, sink, gate, spy, root);
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SteelBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    /// <summary>A PNG that only declares 30000 x 30000: valid header with its CRC and a few bytes of data.</summary>
    private static byte[] PngBomb()
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(30000)).CopyTo(ihdr, 0);
        BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(30000)).CopyTo(ihdr, 4);
        ihdr[8] = 8;
        ihdr[9] = 2;
        Chunk(output, "IHDR", ihdr);
        using var idat = new MemoryStream();
        using (var z = new ZLibStream(idat, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(new byte[16]);
        Chunk(output, "IDAT", idat.ToArray());
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        output.Write(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(data.Length)));
        var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        output.Write(body);
        var crc = 0xFFFFFFFFu;
        foreach (var b in body)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        output.Write(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(~crc)));
    }

    private sealed record Uploaded(TreeDriver Tree, Node File, string Hash, byte[] Content, CurrentPrincipal Principal);

    /// <summary>Stores the content as a Blob, gives a File a current Version that references it and queues it, as the event handler does.</summary>
    private static async Task<Uploaded> UploadAsync(Env env, byte[] content, TreeDriver? existing = null, string name = "photo.jpg")
    {
        var tree = existing ?? await new TreeDriver(env.Db).CreateSpaceAsync();
        var file = await tree.AddAsync(tree.Root, name, NodeKind.File);
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        await using (var scope = env.Db.Scope())
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IStorageIngestion>().StoreBlobAsync(hash, new MemoryStream(content), content.Length, CancellationToken.None);
            await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                var by = new PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, tree.Owner.Value, tree.Owner);
                var at = env.Clock.Now;
                await sp.GetRequiredService<IFileVersionRepository>().AddAsync(
                    new FileVersion(FileVersionId.New(), file.Id, new BlobHash(hash), content.Length, at, at, by, null, true, null), ct);
                await sp.GetRequiredService<IBlobIndex>().AddReferenceAsync(new BlobHash(hash), ct);
                return 0;
            }, CancellationToken.None);
            await new FileVersionCreatedThumbnailHandler(sp.GetRequiredService<IThumbnailRepository>(), env.Clock)
                .HandleAsync(new FileVersionCreated(Guid.NewGuid(), file.Id.Value, tree.Space.Id.Value, hash, content.Length, true, tree.Owner.Value), CancellationToken.None);
        }
        var principal = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.User, tree.Owner.Value, tree.Owner.Value,
            DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        return new Uploaded(tree, file, hash, content, principal);
    }

    private static async Task<NodeException> ReadFailsAsync(Env env, Uploaded u, ThumbnailSize size = ThumbnailSize.M)
    {
        await using var scope = env.Db.Scope();
        return await Assert.ThrowsAsync<NodeException>(async () =>
        {
            await using var _ = await scope.ServiceProvider.GetRequiredService<NodeThumbnails>().GetAsync(u.Principal, u.File.Id.Value, size, null, null, CancellationToken.None);
        });
    }

    // Escenario: una imagen JPEG genera las dos miniaturas
    [Fact]
    public async Task A_JPEG_gets_S_and_M_WebPs_that_are_Blobs_with_a_reference_and_the_task_is_Ready()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(4000, 3000));

        Assert.Equal(ThumbnailRunOutcome.Ready, await env.RunAsync());

        var rows = await env.ThumbnailsAsync(u.Hash);
        Assert.Equal(2, rows.Count);
        var m = rows.Single(r => r.Size == "M");
        var s = rows.Single(r => r.Size == "S");
        Assert.Equal((1024, 768), (m.W, m.H));
        Assert.Equal((256, 192), (s.W, s.H));
        foreach (var hash in new[] { m.Thumb, s.Thumb })
        {
            Assert.Equal("Present", await env.StateAsync(hash));
            Assert.Equal(1L, await env.Db.ScalarAsync<long>($"SELECT \"RefCount\" FROM storage.blobs WHERE \"Hash\" = '{hash}'"));
            Assert.True(await env.Store.ExistsAsync(new BlobHash(hash), CancellationToken.None));
        }
        Assert.Equal(ThumbnailStatus.Ready, (await env.TaskAsync(u.Hash))!.Status);

        await using var scope = env.Db.Scope();
        await using var download = await scope.ServiceProvider.GetRequiredService<NodeThumbnails>().GetAsync(u.Principal, u.File.Id.Value, ThumbnailSize.S, null, null, CancellationToken.None);
        Assert.Equal(s.Thumb, download.Hash);
        using var bytes = new MemoryStream();
        await download.Content.CopyToAsync(bytes);
        Assert.Equal("WEBP", Encoding.ASCII.GetString(bytes.ToArray(), 8, 4));
    }

    // Escenario: dos Files con el mismo contenido comparten la miniatura
    [Fact]
    public async Task Two_Files_with_the_same_content_share_one_task_and_one_pair_of_thumbnails()
    {
        await using var env = await CreateAsync();
        var content = Jpeg(1200, 800);
        var first = await UploadAsync(env, content);
        await UploadAsync(env, content, first.Tree, "copy.jpg");

        Assert.Equal(1, await env.CountAsync("thumbnail_tasks"));
        Assert.Equal(ThumbnailRunOutcome.Ready, await env.RunAsync());
        Assert.Equal(ThumbnailRunOutcome.Idle, await env.RunAsync());
        Assert.Equal(2, await env.CountAsync("thumbnails"));
    }

    // Escenario: un PDF no tiene miniatura
    [Fact]
    public async Task A_PDF_ends_Unsupported_and_the_read_is_404_thumbnail_not_available_with_status_unsupported()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n"), name: "doc.pdf");

        Assert.Equal(ThumbnailRunOutcome.Unsupported, await env.RunAsync());

        Assert.Equal(ThumbnailStatus.Unsupported, (await env.TaskAsync(u.Hash))!.Status);
        Assert.Equal(0, await env.CountAsync("thumbnails"));
        var error = await ReadFailsAsync(env, u);
        Assert.Equal(NodeErrorCodes.ThumbnailNotAvailable, error.Code);
        Assert.Equal("unsupported", error.Extensions!["status"]);
    }

    [Fact]
    public async Task HEIC_with_the_setting_off_is_Unsupported_and_does_not_fail()
    {
        await using var env = await CreateAsync(heic: false);
        var heic = new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0, (byte)'m', (byte)'i', (byte)'f', (byte)'1', 1, 2, 3, 4 };
        var u = await UploadAsync(env, heic, name: "IMG_0001.HEIC");

        Assert.Equal(ThumbnailRunOutcome.Unsupported, await env.RunAsync());

        Assert.Equal(ThumbnailStatus.Unsupported, (await env.TaskAsync(u.Hash))!.Status);
    }

    // Escenario: un JPEG truncado agota los intentos
    [Fact]
    public async Task A_truncated_JPEG_is_retried_with_a_wait_and_ends_Failed_after_MaxAttempts()
    {
        await using var env = await CreateAsync();
        var whole = Jpeg(1600, 1200);
        var u = await UploadAsync(env, whole[..(whole.Length / 3)]);

        Assert.Equal(ThumbnailRunOutcome.Retry, await env.RunAsync());
        Assert.Equal(ThumbnailRunOutcome.Idle, await env.RunAsync()); // the wait has not passed
        var afterFirst = (await env.TaskAsync(u.Hash))!;
        Assert.Equal((ThumbnailStatus.Pending, 1), (afterFirst.Status, afterFirst.Attempts));
        Assert.True(afterFirst.NextAttemptAt > env.Clock.Now);

        env.Clock.Now = Start.AddHours(1);
        Assert.Equal(ThumbnailRunOutcome.Retry, await env.RunAsync());
        env.Clock.Now = Start.AddHours(2);
        Assert.Equal(ThumbnailRunOutcome.Failed, await env.RunAsync());

        var task = (await env.TaskAsync(u.Hash))!;
        Assert.Equal((ThumbnailStatus.Failed, 3), (task.Status, task.Attempts));
        Assert.False(string.IsNullOrEmpty(task.LastError));
        Assert.Equal("failed", (await ReadFailsAsync(env, u)).Extensions!["status"]);
        env.Clock.Now = Start.AddDays(1);
        Assert.Equal(ThumbnailRunOutcome.Idle, await env.RunAsync());
    }

    // Escenario: una imagen por encima de MaxSourcePixels
    [Fact]
    public async Task An_image_above_MaxSourcePixels_fails_at_once_without_retries()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, PngBomb(), name: "bomb.png");

        Assert.Equal(ThumbnailRunOutcome.Failed, await env.RunAsync());

        var task = (await env.TaskAsync(u.Hash))!;
        Assert.Equal((ThumbnailStatus.Failed, 1), (task.Status, task.Attempts));
        Assert.Contains("MaxSourcePixels", task.LastError);
    }

    // Escenario: sin permiso no se ve la miniatura
    [Fact]
    public async Task Without_permission_the_read_is_403_node_action_denied_and_audited()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(800, 600));
        await env.RunAsync();
        env.Gate.Allow = false;

        var error = await ReadFailsAsync(env, u);

        Assert.Equal(StorageAuthorizationErrorCodes.NodeActionDenied, error.Code);
        Assert.Contains(env.Sink.Records, r => r.Action == StorageAuditActions.AccessDenied);
    }

    [Fact]
    public async Task A_read_before_the_task_exists_queues_it_and_answers_pending()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(800, 600));
        await env.ExecAsync("DELETE FROM storage.thumbnail_tasks"); // the event was lost

        var error = await ReadFailsAsync(env, u);

        Assert.Equal("pending", error.Extensions!["status"]);
        Assert.Equal(ThumbnailStatus.Pending, (await env.TaskAsync(u.Hash))!.Status);
        Assert.Equal(ThumbnailRunOutcome.Ready, await env.RunAsync());
    }

    // Escenario: el GC borra las miniaturas de un origen que se borra
    [Fact]
    public async Task When_the_origin_is_collected_its_thumbnails_and_task_go_and_the_WebPs_follow_one_pass_later()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(1200, 800));
        await env.RunAsync();
        var webps = (await env.ThumbnailsAsync(u.Hash)).Select(r => r.Thumb).ToList();
        // The real path of a deletion: the File goes to the trash, its retention expires and PurgeTrash drops its Versions (and their references).
        await u.Tree.TrashWithUseCaseAsync(u.File);
        await env.ExecAsync($"UPDATE storage.nodes SET \"TrashedAt\" = TIMESTAMPTZ '2025-01-01 00:00:00+00' WHERE \"Id\" = '{u.File.Id.Value}'");
        await using (var scope = env.Db.Scope())
            Assert.Empty((await scope.ServiceProvider.GetRequiredService<PurgeTrash>().ExecuteExpiredAsync(CancellationToken.None)).Errors ?? []);
        Assert.Equal(0, await env.CountAsync("file_versions"));

        await env.CollectAsync();
        Assert.Equal(2, await env.CountAsync("thumbnails")); // still inside the grace period
        env.Clock.Now = Start.AddDays(8);
        await env.CollectAsync();
        Assert.Equal("none", await env.StateAsync(u.Hash));
        Assert.Equal(0, await env.CountAsync("thumbnails"));
        Assert.Equal(0, await env.CountAsync("thumbnail_tasks"));
        Assert.All(webps, w => Assert.Equal("Present", env.StateAsync(w).Result));

        await env.CollectAsync(); // the WebPs are unreferenced now: marked
        env.Clock.Now = Start.AddDays(16);
        await env.CollectAsync();

        foreach (var w in webps)
        {
            Assert.Equal("none", await env.StateAsync(w));
            Assert.False(await env.Store.ExistsAsync(new BlobHash(w), CancellationToken.None));
        }
        Assert.Equal(0, await env.CountAsync("blobs"));
    }

    // Escenario: el GC nunca borra una miniatura en uso
    [Fact]
    public async Task A_WebP_referenced_by_a_thumbnail_is_never_collected_and_a_wrong_RefCount_is_corrected()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(1200, 800));
        await env.RunAsync();
        var webps = (await env.ThumbnailsAsync(u.Hash)).Select(r => r.Thumb).ToList();
        await env.ExecAsync($"UPDATE storage.blobs SET \"RefCount\" = 0 WHERE \"Hash\" IN ('{webps[0]}', '{webps[1]}')");

        for (var day = 0; day <= 40; day += 8)
        {
            env.Clock.Now = Start.AddDays(day);
            await env.CollectAsync();
        }

        foreach (var w in webps)
        {
            Assert.Equal("Present", await env.StateAsync(w));
            Assert.True(await env.Store.ExistsAsync(new BlobHash(w), CancellationToken.None));
            Assert.Equal(1L, await env.Db.ScalarAsync<long>($"SELECT \"RefCount\" FROM storage.blobs WHERE \"Hash\" = '{w}'"));
            Assert.Equal(0, await env.Db.ScalarAsync<int>($"SELECT count(*)::int FROM storage.blobs WHERE \"Hash\" = '{w}' AND \"OrphanedAt\" IS NOT NULL"));
        }
        Assert.Equal(2, await env.CountAsync("thumbnails"));
    }

    // Escenario: el origen se borra mientras se genera (barrido real del GC)
    [Fact]
    public async Task When_the_real_sweep_collects_the_origin_while_generating_no_Thumbnail_row_is_written_and_the_WebPs_are_left_for_the_GC()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(1200, 800));
        await env.ExecAsync($"DELETE FROM storage.file_versions WHERE \"BlobHash\" = '{u.Hash}'");
        await env.CollectAsync(); // marks the origin orphan
        env.Clock.Now = Start.AddDays(8);
        env.Generator.WhileGenerating = async () =>
        {
            // The whole sweep (recount, Deleting, engine, row) runs in the middle of the generation; the task is the real one, nobody deletes it by hand.
            env.Generator.WhileGenerating = null;
            Assert.Equal(1, (await env.CollectAsync()).BlobsDeleted);
        };

        Assert.Equal(ThumbnailRunOutcome.Discarded, await env.RunAsync());

        Assert.Equal("none", await env.StateAsync(u.Hash));
        Assert.Equal(0, await env.CountAsync("thumbnails"));
        Assert.Equal(0, await env.CountAsync("thumbnail_tasks"));
        // The two WebPs were stored before the registration: Present without references, so the next mark collects them.
        Assert.Equal(2, await env.Db.ScalarAsync<int>("SELECT count(*)::int FROM storage.blobs WHERE \"State\" = 'Present' AND \"RefCount\" = 0"));
        await env.CollectAsync();
        env.Clock.Now = Start.AddDays(16);
        await env.CollectAsync();
        Assert.Equal(0, await env.CountAsync("blobs"));
    }

    // Defensa: una fila de thumbnails que apunta a un origen Deleting no atasca el borrado
    [Fact]
    public async Task Completing_the_deletion_of_an_origin_also_removes_the_thumbnail_rows_that_point_to_it()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(1200, 800));
        await env.RunAsync();
        await env.ExecAsync($"DELETE FROM storage.file_versions WHERE \"BlobHash\" = '{u.Hash}'");
        // A registration that slipped past the sweep: the origin is Deleting and a thumbnail row still points to it.
        await env.ExecAsync($"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() WHERE \"Hash\" = '{u.Hash}'");
        Assert.Equal(2, await env.CountAsync("thumbnails"));

        await using (var scope = env.Db.Scope())
            await scope.ServiceProvider.GetRequiredService<IBlobIndex>().CompleteDeleteAsync(new BlobHash(u.Hash), CancellationToken.None);

        Assert.Equal("none", await env.StateAsync(u.Hash));
        Assert.Equal(0, await env.CountAsync("thumbnails"));
    }

    // Escenario (N7): el fallo del que lee la imagen con la transaccion abierta
    [Fact]
    public async Task While_the_image_is_generated_no_transaction_is_open_and_no_row_is_locked_and_a_dead_worker_is_reclaimed_after_the_lease()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(1200, 800));
        var idleInTransaction = -1;
        var originLockable = false;
        env.Generator.WhileGenerating = async () =>
        {
            idleInTransaction = await env.Db.ScalarAsync<int>("SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() AND state LIKE 'idle in transaction%'");
            // NOWAIT fails at once if anybody holds the row of the origin or the claimed task.
            originLockable = await env.Db.ScalarAsync<int>(
                $"SELECT (SELECT count(*) FROM (SELECT 1 FROM storage.blobs WHERE \"Hash\" = '{u.Hash}' FOR UPDATE NOWAIT) a)::int + (SELECT count(*) FROM (SELECT 1 FROM storage.thumbnail_tasks WHERE \"BlobHash\" = '{u.Hash}' FOR UPDATE NOWAIT) b)::int") == 2;
        };

        Assert.Equal(ThumbnailRunOutcome.Ready, await env.RunAsync());
        Assert.Equal(0, idleInTransaction);
        Assert.True(originLockable);

        // A worker that claims and dies: the task stays Processing until the lease expires, then the next claim takes it over.
        await env.ExecAsync($"UPDATE storage.thumbnail_tasks SET \"Status\" = 'Pending', \"NextAttemptAt\" = NULL WHERE \"BlobHash\" = '{u.Hash}'");
        await using (var scope = env.Db.Scope())
        {
            var claimed = await scope.ServiceProvider.GetRequiredService<IThumbnailRepository>().ClaimNextAsync(env.Clock.Now, TimeSpan.FromMinutes(2), CancellationToken.None);
            Assert.Equal(ThumbnailStatus.Processing, claimed!.Status);
        }
        Assert.Equal(ThumbnailRunOutcome.Idle, await env.RunAsync()); // lease still valid
        env.Clock.Now = Start.AddMinutes(5);
        Assert.Equal(ThumbnailRunOutcome.Ready, await env.RunAsync());
        Assert.Equal(3, (await env.TaskAsync(u.Hash))!.Attempts); // the run, the claim that died, the takeover
    }

    [Fact]
    public async Task Two_workers_claiming_at_once_never_get_the_same_task()
    {
        await using var env = await CreateAsync();
        var a = await UploadAsync(env, Jpeg(300, 200));
        var b = await UploadAsync(env, Jpeg(301, 200), a.Tree, "b.jpg");
        Assert.NotEqual(a.Hash, b.Hash);

        var claims = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var scope = env.Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<IThumbnailRepository>().ClaimNextAsync(env.Clock.Now, TimeSpan.FromMinutes(2), CancellationToken.None);
        }));

        Assert.All(claims, c => Assert.NotNull(c));
        Assert.NotEqual(claims[0]!.Source, claims[1]!.Source);
    }

    // The paths that delete content only delete Versions: Blob rows (and so thumbnails) go only through the sweep of the GC.
    [Fact]
    public async Task Deleting_the_Versions_of_a_File_leaves_the_thumbnails_until_the_Blob_is_swept()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(900, 600));
        await env.RunAsync();
        await env.ExecAsync($"DELETE FROM storage.file_versions WHERE \"BlobHash\" = '{u.Hash}'");

        Assert.Equal(2, await env.CountAsync("thumbnails"));
        Assert.Equal(1, await env.CountAsync("thumbnail_tasks"));
        Assert.Equal("Present", await env.StateAsync(u.Hash));
    }

    [Fact]
    public async Task A_claim_skips_the_task_another_transaction_holds_instead_of_waiting_for_it()
    {
        await using var env = await CreateAsync();
        var a = await UploadAsync(env, Jpeg(300, 200));
        var b = await UploadAsync(env, Jpeg(301, 200), a.Tree, "b.jpg");
        await env.ExecAsync($"UPDATE storage.thumbnail_tasks SET \"CreatedAt\" = \"CreatedAt\" - interval '1 hour' WHERE \"BlobHash\" = '{a.Hash}'");

        // Another worker has the first task locked and is not done.
        await using var holder = new Npgsql.NpgsqlConnection(env.Db.ConnectionString);
        await holder.OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await using (var lockFirst = new Npgsql.NpgsqlCommand($"SELECT 1 FROM storage.thumbnail_tasks WHERE \"BlobHash\" = '{a.Hash}' FOR UPDATE", holder, transaction))
            await lockFirst.ExecuteScalarAsync();

        await using var scope = env.Db.Scope();
        var claim = scope.ServiceProvider.GetRequiredService<IThumbnailRepository>().ClaimNextAsync(env.Clock.Now, TimeSpan.FromMinutes(2), CancellationToken.None);
        var finished = await Task.WhenAny(claim, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(claim, finished);
        Assert.Equal(b.Hash, (await claim)!.Source.Value);
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task A_read_of_a_Version_whose_Blob_is_not_Present_answers_unavailable_not_pending_forever()
    {
        await using var env = await CreateAsync();
        var u = await UploadAsync(env, Jpeg(800, 600));
        await env.ExecAsync("DELETE FROM storage.thumbnail_tasks");
        await env.ExecAsync($"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = now() WHERE \"Hash\" = '{u.Hash}'");

        var error = await ReadFailsAsync(env, u);

        Assert.Equal("unavailable", error.Extensions!["status"]);
        Assert.Null(await env.TaskAsync(u.Hash));
    }
}
