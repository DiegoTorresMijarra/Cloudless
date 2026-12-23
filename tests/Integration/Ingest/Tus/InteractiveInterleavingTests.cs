using System.Net;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Integration.Tests.Storage;
using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Maintenance;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using static DeviceCloud.Integration.Tests.Ingest.Tus.InteractiveTusTests;

namespace DeviceCloud.Integration.Tests.Ingest.Tus;

/// <summary>Issue 0174: the interleavings I9 to I16 of the interactive upload (ingest.md 12.6), forced with the pause hooks.</summary>
public sealed class InteractiveInterleavingTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // I9, escenario: reserva de backup llega entre la comprobacion previa y la consolidacion
    [Fact]
    public async Task I9_a_backup_reservation_made_after_the_pre_check_makes_the_commit_fail_without_exceeding_the_quota()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        await UploadAsync(w, await RegisterAsync(w, 8_000, "used.bin", seed: 1));
        await SetQuotaAsync(w, await RootAsync(w), w.PersonalSpace, 10_000);
        var t = await RegisterAsync(w, 1_500, "late.bin", seed: 2);
        var (client, location) = await CreateAsync(w, t);
        w.Storage.Commit = async (_, real) =>
        {
            await using var scope = w.Host.Factory.Services.CreateAsyncScope();
            var reserved = await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().ReserveQuotaAsync(
                new QuotaReservationRequest("BackupRun", Guid.NewGuid(), w.PersonalSpace, w.Lucia, 1_000, DateTimeOffset.UtcNow.AddHours(1)), default);
            Assert.IsType<QuotaReservationResult.Reserved>(reserved);
            return await real();
        };

        using var patched = await PatchRestAsync(client, location, t);

        await AssertFailedAsync(w, t, "quota_exceeded");
        Assert.Equal(1, await VersionsAsync(w));
        Assert.Equal((8_000L, 1_000L), await UsageAsync(w, w.PersonalSpace));
    }

    // I10: la carpeta destino se envia a la papelera durante la subida
    [Theory]
    [InlineData("during-commit")]
    [InlineData("before-folders")]
    public async Task I10_a_destination_trashed_during_the_finalization_fails_and_nothing_hangs_from_it(string moment)
    {
        var locks = new ScriptedLockHook();
        await using var w = await StartAsync(locks);
        var docs = await FolderAsync(w, w.PersonalRoot, "Docs");
        var t = await RegisterAsync(w, 2_000, moment == "before-folders" ? "sub/x.bin" : "x.bin", parent: docs);
        var (client, location) = await CreateAsync(w, t);
        Task Trash() => OkAsync(w, HttpMethod.Delete, $"/api/nodes/{docs}", null, w.LuciaPwa);

        if (moment == "before-folders")
        {
            w.Storage.Store = async (_, real) =>
            {
                await Trash();
                return await real();
            };
            using var patched = await PatchRestAsync(client, location, t);
        }
        else
        {
            using var patched = await PausedInCommitAsync(w, locks, () => PatchRestAsync(client, location, t), Trash);
        }

        await AssertFailedAsync(w, t, "node_in_trash");
        Assert.Equal(0, await VersionsAsync(w));
        Assert.Equal(0L, Convert.ToInt64(await w.ScalarAsync($"SELECT count(*) FROM storage.nodes WHERE \"Name\" = 'x.bin'")));
    }

    // I11: el destino se mueve a otro Espacio durante la subida
    [Theory]
    [InlineData(100_000L, true)]
    [InlineData(1_000L, false)]
    public async Task I11_a_destination_moved_to_another_Space_is_charged_to_and_limited_by_the_new_one(long quota, bool fits)
    {
        var locks = new ScriptedLockHook();
        await using var w = await StartAsync(locks);
        var root = await RootAsync(w);
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name = "Fotos", ownerUserId = w.Lucia }, root);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        var (fotos, fotosRoot) = (body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid());
        await SetQuotaAsync(w, root, fotos, quota);
        var docs = await FolderAsync(w, w.PersonalRoot, "Docs");
        var t = await RegisterAsync(w, 2_000, "x.bin", parent: docs);
        var (client, location) = await CreateAsync(w, t);

        using var patched = await PausedInCommitAsync(w, locks, () => PatchRestAsync(client, location, t),
            () => OkAsync(w, HttpMethod.Patch, $"/api/nodes/{docs}", new { parentId = fotosRoot, confirm = true }, w.LuciaPwa));

        if (fits) AssertCommitted(await StatusAsync(w, t), "x.bin");
        else await AssertFailedAsync(w, t, "quota_exceeded");
        Assert.Equal((0L, 0L), await UsageAsync(w, w.PersonalSpace));
        Assert.Equal((fits ? 2_000L : 0L, 0L), await UsageAsync(w, fotos));
    }

    // I12, escenario: la recoleccion de basura esta borrando el mismo contenido
    [Fact]
    public async Task I12_a_Blob_the_GC_is_deleting_leaves_the_upload_pending_and_finalize_creates_the_Version_afterwards()
    {
        var clock = new OffsetClock();
        CollectGarbageConcurrencyPropertyTests.ProbeStore? store = null;
        await using var w = await TusWorld.StartAsync(fixture, new() { ["Ingest:StoreRetryBaseDelay"] = "00:00:00.001" }, clock: clock, configure: s =>
        {
            var original = s.Last(d => d.ServiceType == typeof(IBlobStore));
            s.Replace(ServiceDescriptor.Describe(typeof(IBlobStore), sp => store = new CollectGarbageConcurrencyPropertyTests.ProbeStore(
                (IBlobStore)(original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!))),
                ServiceLifetime.Singleton));
        });
        var content = new TusGeneratedData(3_000, 5);
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
        {
            await using var source = content.OpenAt(0);
            Assert.Equal(BlobStoreResult.Stored, await scope.ServiceProvider.GetRequiredService<IStorageIngestion>()
                .StoreBlobAsync(content.Sha256Hex(), source, content.Size, default));
        }
        await CollectAsync(w); // marks the orphan
        clock.Advance(TimeSpan.FromDays(8));
        var token = await w.Host.MintAsync("pwa", userId: w.Lucia);
        var t = await RegisterAsync(w, content.Size, "same.bin", bearer: token, seed: 5);
        var (client, location) = await CreateAsync(w, t);
        var deleting = 0;
        store!.BeforeDelete = async _ =>
        {
            deleting++;
            using var patched = await PatchRestAsync(client, location, t);
            await TusWorld.AssertProblemAsync(patched, HttpStatusCode.ServiceUnavailable, "blob_unavailable");
            Assert.Equal("30", patched.Headers.GetValues("Retry-After").Single());
            Assert.Equal("PendingRetry", await w.StateAsync(t.UploadId));
            Assert.Single(StagingFiles(w));
            Assert.Equal(0, await VersionsAsync(w));
        };

        await CollectAsync(w);
        store.BeforeDelete = null;
        Assert.Equal(1, deleting);
        var finalized = await SendAsync(w.Host, HttpMethod.Post, $"/api/uploads/{t.UploadId}/finalize", null, token);

        Assert.True(finalized.IsSuccessStatusCode, await finalized.Content.ReadAsStringAsync());
        AssertCommitted(await StatusAsync(w, t), "same.bin");
        Assert.Equal(1, await VersionsAsync(w));
        Assert.Empty(StagingFiles(w));
    }

    // I13 y escenario: dos subidas simultaneas con el mismo nombre
    [Theory]
    [InlineData("AddVersion")]
    [InlineData("FailIfExists")]
    [InlineData("CreateWithSuffix")]
    public async Task I13_two_uploads_of_the_same_name_that_finish_at_once_follow_their_name_policy(string policy)
    {
        var locks = new ScriptedLockHook();
        await using var w = await StartAsync(locks);
        var existing = policy == "CreateWithSuffix";
        if (existing) await UploadAsync(w, await RegisterAsync(w, 100, "foto.jpg", seed: 1));
        var first = await RegisterAsync(w, 1_000, "foto.jpg", policy: policy, seed: 2);
        var second = await RegisterAsync(w, 2_000, "foto.jpg", policy: policy, seed: 3);
        var (client1, location1) = await CreateAsync(w, first);
        var (client2, location2) = await CreateAsync(w, second);
        Task<HttpResponseMessage>? other = null;

        // The first commit stops with its File written and uncommitted: the second one has to wait for it in the database.
        using var patched1 = await PausedAtAsync(locks, StorageLockPoints.Counter, () => PatchRestAsync(client1, location1, first), async () =>
        {
            using (ExecutionContext.SuppressFlow()) other = Task.Run(() => PatchRestAsync(client2, location2, second));
            await w.WaitForBlockedBackendAsync();
        });
        using var patched2 = await other!.WaitAsync(Patience);

        Assert.NotEqual(HttpStatusCode.InternalServerError, patched1.StatusCode);
        Assert.NotEqual(HttpStatusCode.InternalServerError, patched2.StatusCode);
        var files = Convert.ToString(await w.ScalarAsync(
            "SELECT string_agg(n.\"Name\" || ':' || (SELECT count(*) FROM storage.file_versions v WHERE v.\"NodeId\" = n.\"Id\"), ',' ORDER BY n.\"Name\") FROM storage.nodes n WHERE n.\"Name\" LIKE 'foto%'"));
        switch (policy)
        {
            case "AddVersion":
                AssertCommitted(await StatusAsync(w, first), "foto.jpg");
                AssertCommitted(await StatusAsync(w, second), "foto.jpg");
                Assert.Equal("foto.jpg:2", files);
                break;
            case "FailIfExists":
                AssertCommitted(await StatusAsync(w, first), "foto.jpg");
                await AssertFailedAsync(w, second, "name_conflict");
                Assert.Equal("foto.jpg:1", files);
                break;
            default:
                AssertCommitted(await StatusAsync(w, first), "foto (1).jpg");
                AssertCommitted(await StatusAsync(w, second), "foto (2).jpg");
                Assert.Equal("foto (1).jpg:1,foto (2).jpg:1,foto.jpg:1", files);
                break;
        }
    }

    // I14: se revoca write entre la subida y el commit; CommitVersionAsync vuelve a autorizar.
    [Fact]
    public async Task I14_write_revoked_before_the_commit_authorizes_again_and_fails_as_denied()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var docs = await FolderAsync(w, w.PersonalRoot, "Docs");
        var (pablo, token) = await PabloAsync(w);
        await AclAsync(w, docs, pablo, ["read", "write"], []);
        var t = await RegisterAsync(w, 2_000, "b.bin", parent: docs, bearer: token);
        var (client, location) = await CreateAsync(w, t);
        w.Storage.Commit = async (_, real) =>
        {
            await AclAsync(w, docs, pablo, ["read"], []);
            return await real();
        };

        using var patched = await PatchRestAsync(client, location, t);

        await AssertFailedAsync(w, t, "denied");
        Assert.Equal(0, await VersionsAsync(w));
    }

    // I14 dentro de la ventana aceptada (authorization.md 5.5): la decisión ya está tomada y solo faltan los bloqueos.
    [Fact]
    public async Task I14_write_revoked_after_the_commit_authorized_leaves_the_accepted_window()
    {
        var locks = new ScriptedLockHook();
        await using var w = await StartAsync(locks);
        var docs = await FolderAsync(w, w.PersonalRoot, "Docs");
        var (pablo, token) = await PabloAsync(w);
        await AclAsync(w, docs, pablo, ["read", "write"], []);
        var t = await RegisterAsync(w, 2_000, "b.bin", parent: docs, bearer: token);
        var (client, location) = await CreateAsync(w, t);

        using var patched = await PausedInCommitAsync(w, locks, () => PatchRestAsync(client, location, t), () => AclAsync(w, docs, pablo, ["read"], []));

        AssertCommitted(await StatusAsync(w, t), "b.bin");
        Assert.Equal(1, await VersionsAsync(w));
    }

    // I15, escenario: Sesion revocada a mitad
    [Theory]
    [InlineData("session-revoked")]
    [InlineData("user-deactivated")]
    public async Task I15_after_losing_the_Session_the_next_PATCH_is_401_and_the_upload_expires_without_a_Version(string how)
    {
        var clock = new OffsetClock();
        await using var w = await TusWorld.StartAsync(fixture, clock: clock);
        var session = Guid.NewGuid();
        var token = await w.Host.MintAsync("pwa", userId: w.Lucia, sessionId: session);
        var t = await RegisterAsync(w, 4_000, "half.bin", bearer: token);
        var (client, location) = await CreateAsync(w, t);
        using (var half = await client.PatchAsync(location, 0, new TusLimitedStream(t.Data.OpenAt(0), 2_000), 2_000))
            Assert.Equal(HttpStatusCode.NoContent, half.StatusCode);

        if (how == "session-revoked")
        {
            await using var scope = w.Host.Factory.Services.CreateAsyncScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<IIdentityProvider>().RevokeSessionAsync(new SessionId(session), default));
        }
        else
        {
            await OkAsync(w, HttpMethod.Post, $"/api/admin/users/{w.Lucia}/deactivate", null, await RootAsync(w));
        }
        using var rest = await PatchRestAsync(client, location, t, 2_000);

        Assert.Equal(HttpStatusCode.Unauthorized, rest.StatusCode);
        TimeSpan inactivity, grant;
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
        {
            var current = scope.ServiceProvider.GetRequiredService<IIngestSettings>().Current;
            (inactivity, grant) = (current.UploadInactivityExpiry, current.InteractiveGrantMaxAge);
        }
        clock.Advance(inactivity + TimeSpan.FromMinutes(1));
        await ExpireAsync(w);
        Assert.Equal("Ready", await w.StateAsync(t.UploadId));
        Assert.Empty(StagingFiles(w));
        clock.Advance(grant);
        await ExpireAsync(w);
        Assert.Equal("Cancelled", await w.StateAsync(t.UploadId));
        Assert.Equal(0, await VersionsAsync(w));
    }

    // I16: el superadmin baja MaxFileBytes con la subida a medias
    [Fact]
    public async Task I16_lowering_the_maximum_file_size_does_not_cut_an_admitted_upload()
    {
        const int MiB = 1024 * 1024;
        await using var w = await TusWorld.StartAsync(fixture);
        var root = await RootAsync(w);
        var t = await RegisterAsync(w, 3 * MiB, "big.bin");
        var (client, location) = await CreateAsync(w, t);
        async Task PatchChunkAsync(long offset)
        {
            using var patched = await client.PatchAsync(location, offset, new TusLimitedStream(t.Data.OpenAt(offset), MiB), MiB);
            Assert.Equal(HttpStatusCode.NoContent, patched.StatusCode);
        }
        await PatchChunkAsync(0);

        await SetSettingAsync(w, root, "Ingest:MaxPatchBytes", MiB);
        await SetSettingAsync(w, root, "Ingest:MaxFileBytes", MiB);
        await PatchChunkAsync(MiB);
        await PatchChunkAsync(2 * MiB);

        AssertCommitted(await StatusAsync(w, t), "big.bin");
        var later = await SendAsync(w.Host, HttpMethod.Post, "/api/uploads/interactive",
            new { parentNodeId = w.PersonalRoot, items = new[] { new { clientKey = "1", relativePath = "next.bin", size = 3 * MiB, mtime = "2026-02-01T10:00:00Z", namePolicy = "AddVersion" } } }, w.LuciaPwa);
        Assert.Equal("file_too_large", (await JsonAsync(later)).GetProperty("items")[0].GetProperty("error").GetProperty("code").GetString());
    }

    // I16: el superadmin baja MaxFileBytes entre el registro y el POST de tus
    [Fact]
    public async Task I16_lowering_the_maximum_file_size_before_the_tus_creation_does_not_refuse_a_registered_upload()
    {
        const int MiB = 1024 * 1024;
        await using var w = await TusWorld.StartAsync(fixture);
        var root = await RootAsync(w);
        var t = await RegisterAsync(w, 3 * MiB, "big.bin");

        await SetSettingAsync(w, root, "Ingest:MaxPatchBytes", MiB);
        await SetSettingAsync(w, root, "Ingest:MaxFileBytes", MiB);
        var (client, location) = await CreateAsync(w, t);
        for (var offset = 0; offset < 3 * MiB; offset += MiB)
        {
            using var patched = await client.PatchAsync(location, offset, new TusLimitedStream(t.Data.OpenAt(offset), MiB), MiB);
            Assert.Equal(HttpStatusCode.NoContent, patched.StatusCode);
        }

        AssertCommitted(await StatusAsync(w, t), "big.bin");
    }

    private Task<TusWorld> StartAsync(ScriptedLockHook locks) => TusWorld.StartAsync(fixture, configure: s =>
    {
        s.RemoveAll<IStorageLockHook>();
        s.AddSingleton<IStorageLockHook>(locks);
    });

    /// <summary>Runs <paramref name="patch"/> until it reaches <paramref name="point"/> and keeps it there while <paramref name="whilePaused"/> runs.</summary>
    private static async Task<HttpResponseMessage> PausedAtAsync(ScriptedLockHook locks, string point, Func<Task<HttpResponseMessage>> patch,
        Func<Task> whilePaused, Func<bool>? armed = null)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hits = 0;
        locks.OnLock = async (p, _, _) =>
        {
            if (p != point || armed?.Invoke() == false || Interlocked.Exchange(ref hits, 1) != 0) return;
            reached.SetResult();
            await release.Task.WaitAsync(Patience);
        };
        var running = patch();
        Assert.Same(reached.Task, await Task.WhenAny(reached.Task, running));
        try { await whilePaused().WaitAsync(Patience); }
        finally { release.SetResult(); }
        return await running;
    }

    /// <summary>Pauses the commit of the finalization after its unlocked reads, before it locks the Nodes.</summary>
    private static Task<HttpResponseMessage> PausedInCommitAsync(TusWorld w, ScriptedLockHook locks, Func<Task<HttpResponseMessage>> patch, Func<Task> whilePaused)
    {
        var committing = false;
        w.Storage.Commit = (_, real) =>
        {
            committing = true;
            return real();
        };
        return PausedAtAsync(locks, StorageLockPoints.BeforeOrderedNodes, patch, whilePaused, () => committing);
    }

    private static async Task<string> RootAsync(TusWorld w)
    {
        await SeedUserAsync(w.Host, "root", DeviceCloud.Identity.Domain.GlobalRole.Superadmin);
        return await LoginAsync(w.Host, "root");
    }

    private static async Task OkAsync(TusWorld w, HttpMethod method, string uri, object? body, string bearer)
    {
        var response = await SendAsync(w.Host, method, uri, body, bearer);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static Task SetQuotaAsync(TusWorld w, string root, Guid space, long quota) =>
        OkAsync(w, HttpMethod.Put, $"/api/spaces/{space}/quota", new { quotaBytes = quota }, root);

    private static async Task SetSettingAsync(TusWorld w, string root, string key, long value)
    {
        var listed = await SendAsync(w.Host, HttpMethod.Get, "/api/admin/settings", null, root);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var version = (await JsonAsync(listed)).EnumerateArray().Where(s => s.GetProperty("key").GetString() == key).Select(s => s.GetProperty("version").GetInt32()).Single();
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/admin/settings/{key}") { Content = System.Net.Http.Json.JsonContent.Create(new { value }) };
        request.Headers.Authorization = new("Bearer", root);
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        var response = await w.Host.SecureClient().SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<(long Used, long Reserved)> UsageAsync(TusWorld w, Guid space) => (
        Convert.ToInt64(await w.ScalarAsync($"SELECT coalesce(sum(\"UsedBytes\"), 0) FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{space}'")),
        Convert.ToInt64(await w.ScalarAsync($"SELECT coalesce(sum(\"ReservedBytes\"), 0) FROM storage.usage_counters WHERE \"ScopeType\" = 'Space' AND \"ScopeId\" = '{space}'")));

    private static async Task AssertFailedAsync(TusWorld w, Target t, string code)
    {
        var status = await StatusAsync(w, t);
        Assert.Equal(("failed", code), (Text(status, "state"), status.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : null));
        Assert.Empty(StagingFiles(w));
    }

    private static string[] StagingFiles(TusWorld w) =>
        Directory.Exists(w.StagingRoot) ? Directory.GetFiles(w.StagingRoot, "*", SearchOption.AllDirectories) : [];

    private static async Task CollectAsync(TusWorld w)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CollectGarbage>().ExecuteAsync(default);
    }

    private static async Task ExpireAsync(TusWorld w)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ExpireInactiveUploadsPass>().RunAsync(default);
    }

    /// <summary>The real clock moved forward: tokens and timers keep working.</summary>
    private sealed class OffsetClock : TimeProvider
    {
        private long _offset;
        public void Advance(TimeSpan by) => Interlocked.Add(ref _offset, by.Ticks);
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _offset));
    }
}
