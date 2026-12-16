using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Ingest.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Ingest;

/// <summary>Issue 0107: the ingest schema, the facades against PostgreSQL and the atomic transitions (ingest.md 3, 6.6).</summary>
public sealed class IngestPersistenceTests(IngestDatabaseFixture fixture) : IClassFixture<IngestDatabaseFixture>
{
    private static async Task<IReadOnlyList<RegisteredUpload>> RegisterAsync(IngestTestDatabase db, bool ready, params UploadGrant[] grants)
    {
        await using var scope = db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IIngestUploads>().RegisterAsync(grants, ready, CancellationToken.None);
    }

    private static async Task<UploadStatus?> StatusAsync(IngestTestDatabase db, string id)
    {
        await using var scope = db.Scope();
        return await scope.ServiceProvider.GetRequiredService<IIngestQueries>().GetAsync(id, CancellationToken.None);
    }

    [Fact]
    public async Task The_migration_creates_the_tables_and_indexes_of_the_ingest_schema()
    {
        await using var db = await fixture.CreateAsync();

        Assert.Equal("ingest.uploads", await db.ScalarAsync<string>("SELECT coalesce(to_regclass('ingest.uploads')::text, '(missing)')"));
        Assert.Equal("ingest.ingest_maintenance_runs", await db.ScalarAsync<string>("SELECT coalesce(to_regclass('ingest.ingest_maintenance_runs')::text, '(missing)')"));
        var indexes = await db.ScalarAsync<string>("SELECT coalesce(string_agg(indexname, ',' ORDER BY indexname), '') FROM pg_indexes WHERE schemaname = 'ingest' AND tablename = 'uploads'");
        foreach (var name in new[] { "UX_uploads_CorrelationId_GrantKey", "UX_uploads_TusResourceId", "IX_uploads_DeviceId_State", "IX_uploads_CorrelationId_State", "IX_uploads_State_LastActivityAt" })
            Assert.Contains(name, indexes);
        Assert.Equal("ingest", await db.ScalarAsync<string>("SELECT coalesce((SELECT schemaname FROM pg_tables WHERE tablename = '__ef_migrations_history'), '(missing)')"));
    }

    // Escenario: registrar el mismo (CorrelationId, GrantKey) dos veces devuelve el mismo UploadId
    [Fact]
    public async Task Registering_the_same_grant_twice_returns_the_same_upload_and_one_row()
    {
        await using var db = await fixture.CreateAsync();
        var grant = IngestData.Grant(Guid.NewGuid(), "g1");

        var first = await RegisterAsync(db, false, grant);
        var second = await RegisterAsync(db, false, grant);

        Assert.Equal(first[0].UploadId, second[0].UploadId);
        Assert.Equal(1, await db.ScalarAsync<long>("SELECT count(*) FROM ingest.uploads"));
        Assert.Equal("Waiting", (await StatusAsync(db, first[0].UploadId))!.State);
    }

    [Fact]
    public async Task Registering_ready_stores_Ready_with_the_reservation_of_the_grant()
    {
        await using var db = await fixture.CreateAsync();
        var reservation = Guid.NewGuid();

        var registered = await RegisterAsync(db, true, IngestData.Grant(Guid.NewGuid(), "g1", reservation: reservation));

        Assert.Equal("Ready", (await StatusAsync(db, registered[0].UploadId))!.State);
        Assert.Equal(reservation, await db.ScalarAsync<Guid>("SELECT \"QuotaReservationId\" FROM ingest.uploads"));
    }

    [Fact]
    public async Task Two_concurrent_registrations_of_the_same_grant_end_with_one_row_and_one_upload_id()
    {
        await using var db = await fixture.CreateAsync();
        var grant = IngestData.Grant(Guid.NewGuid(), "g1");
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        db.Hook.OnLock = async (point, _, _) =>
        {
            if (point != IngestLockPoints.Insert) return;
            db.Hook.OnLock = null;
            paused.SetResult();
            await release.Task;
        };

        var a = RegisterAsync(db, false, grant);
        var reached = await Task.WhenAny(paused.Task, a, Task.Delay(TimeSpan.FromSeconds(30))); // bounded wait for the hook, not a guess of time
        Assert.Same(paused.Task, reached); // the first transaction holds the inserted row
        var b = RegisterAsync(db, false, grant);
        await db.WaitForBlockedBackendAsync(); // the second one waits on the unique index
        release.SetResult();
        var results = await Task.WhenAll(a, b);

        Assert.Equal(results[0][0].UploadId, results[1][0].UploadId);
        Assert.Equal(1, await db.ScalarAsync<long>("SELECT count(*) FROM ingest.uploads"));
    }

    // Escenario: activar R1 pone Ready y la reserva en todas sus subidas; las de R2 siguen Waiting
    [Fact]
    public async Task Activating_a_correlation_sets_Ready_and_the_reservation_without_touching_other_correlations()
    {
        await using var db = await fixture.CreateAsync();
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();
        var q1 = Guid.NewGuid();
        await RegisterAsync(db, false, IngestData.Grant(r1, "a"), IngestData.Grant(r1, "b"), IngestData.Grant(r1, "c"));
        var other = await RegisterAsync(db, false, IngestData.Grant(r2, "a"));
        await using var scope = db.Scope();

        var moved = await scope.ServiceProvider.GetRequiredService<IIngestUploads>().ActivateAsync(r1, q1, CancellationToken.None);

        Assert.Equal(3, moved);
        Assert.Equal(3, await db.ScalarAsync<long>($"SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready' AND \"QuotaReservationId\" = '{q1}'"));
        var untouched = await StatusAsync(db, other[0].UploadId);
        Assert.Equal("Waiting", untouched!.State);
        Assert.Null(await db.ScalarAsync<Guid?>($"SELECT \"QuotaReservationId\" FROM ingest.uploads WHERE \"CorrelationId\" = '{r2}'"));
        // idempotent: repeating moves nothing
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IIngestUploads>().ActivateAsync(r1, q1, CancellationToken.None));
    }

    // Plan de ficheros vacíos (PM): sin reserva, las subidas pasan a Ready sin reserva fijada
    [Fact]
    public async Task Activating_without_a_reservation_moves_the_uploads_to_Ready_with_no_reservation()
    {
        await using var db = await fixture.CreateAsync();
        var r1 = Guid.NewGuid();
        await RegisterAsync(db, false, IngestData.Grant(r1, "a", size: 0), IngestData.Grant(r1, "b", size: 0));
        await using var scope = db.Scope();

        var moved = await scope.ServiceProvider.GetRequiredService<IIngestUploads>().ActivateAsync(r1, null, CancellationToken.None);

        Assert.Equal(2, moved);
        Assert.Equal(2, await db.ScalarAsync<long>("SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready' AND \"QuotaReservationId\" IS NULL"));
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IIngestUploads>().ActivateAsync(r1, null, CancellationToken.None));
    }

    // Una concesión convertida en una Ejecución sin reserva se registra Ready sin reserva
    [Fact]
    public async Task A_ready_registration_without_a_reservation_is_accepted()
    {
        await using var db = await fixture.CreateAsync();
        var r1 = Guid.NewGuid();

        await RegisterAsync(db, true, IngestData.Grant(r1, "a", size: 0));

        Assert.Equal(1, await db.ScalarAsync<long>("SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready' AND \"QuotaReservationId\" IS NULL"));
    }

    // Una subida con bytes nunca queda Ready sin reserva
    [Fact]
    public async Task A_ready_registration_with_bytes_and_no_reservation_is_rejected()
    {
        await using var db = await fixture.CreateAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => RegisterAsync(db, true, IngestData.Grant(Guid.NewGuid(), "a", size: 5)));

        Assert.Equal(0, await db.ScalarAsync<long>("SELECT count(*) FROM ingest.uploads"));
    }

    // Escenario B1: un fallo a mitad de la activación no deja ninguna subida Ready
    [Fact]
    public async Task A_fault_on_the_third_row_leaves_no_upload_Ready_and_the_repetition_activates_all()
    {
        await using var db = await fixture.CreateAsync();
        var r1 = Guid.NewGuid();
        var q1 = Guid.NewGuid();
        await RegisterAsync(db, false, IngestData.Grant(r1, "a"), IngestData.Grant(r1, "b"), IngestData.Grant(r1, "c"));
        db.Hook.OnLock = (point, key, _) =>
            point == IngestLockPoints.ActivateRow && key == "3" ? throw new InvalidOperationException("injected fault") : Task.CompletedTask;

        await using (var scope = db.Scope())
            await Assert.ThrowsAnyAsync<Exception>(() => scope.ServiceProvider.GetRequiredService<IIngestUploads>().ActivateAsync(r1, q1, CancellationToken.None));

        Assert.Equal(0, await db.ScalarAsync<long>("SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready'"));
        Assert.Equal(0, await db.ScalarAsync<long>("SELECT count(*) FROM ingest.uploads WHERE \"QuotaReservationId\" IS NOT NULL"));

        db.Hook.OnLock = null;
        await using var again = db.Scope();
        Assert.Equal(3, await again.ServiceProvider.GetRequiredService<IIngestUploads>().ActivateAsync(r1, q1, CancellationToken.None));
        Assert.Equal(3, await db.ScalarAsync<long>("SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Ready'"));
    }

    // Escenario: cancelar una subida en Receiving la pasa a Cancelled y borra su staging
    [Fact]
    public async Task Cancelling_a_receiving_upload_marks_it_Cancelled_and_deletes_its_staging()
    {
        await using var db = await fixture.CreateAsync();
        var correlation = Guid.NewGuid();
        var registered = await RegisterAsync(db, true, IngestData.Grant(correlation, "a", reservation: Guid.NewGuid()));
        var staging = StagingKey.New();
        await db.Staging.CreateAsync(staging.Value, CancellationToken.None);
        await db.ArrangeAsync(async (repo, ct) =>
        {
            var upload = (await repo.LockAsync(new UploadId(registered[0].UploadId), ct))!;
            upload.BeginReceiving(TusResourceId.New(), staging, IngestData.Now);
            await repo.UpdateAsync(upload, ct);
        });
        await using var scope = db.Scope();

        var cancelled = await scope.ServiceProvider.GetRequiredService<IIngestUploads>().CancelAsync(correlation, "grant_expired", CancellationToken.None);

        Assert.Equal(1, cancelled);
        var status = await StatusAsync(db, registered[0].UploadId);
        Assert.Equal("Cancelled", status!.State);
        Assert.Equal("grant_expired", status.CancelReason);
        Assert.False(db.Staging.Exists(staging.Value));
    }

    // Escenario: cancelar una subida Finalizing solo marca CancelRequested
    [Fact]
    public async Task Cancelling_a_finalizing_upload_only_marks_CancelRequested_and_keeps_its_staging()
    {
        await using var db = await fixture.CreateAsync();
        var correlation = Guid.NewGuid();
        var registered = await RegisterAsync(db, true, IngestData.Grant(correlation, "a", reservation: Guid.NewGuid()));
        var staging = StagingKey.New();
        await db.Staging.CreateAsync(staging.Value, CancellationToken.None);
        await db.ArrangeAsync(async (repo, ct) =>
        {
            var upload = (await repo.LockAsync(new UploadId(registered[0].UploadId), ct))!;
            upload.BeginReceiving(TusResourceId.New(), staging, IngestData.Now);
            upload.RecordProgress(100, IngestData.Now);
            upload.ClaimFinalization(FinalizeToken.New(), IngestData.Now, TimeSpan.FromMinutes(5));
            await repo.UpdateAsync(upload, ct);
        });
        await using var scope = db.Scope();

        var marked = await scope.ServiceProvider.GetRequiredService<IIngestUploads>().CancelUploadsAsync([registered[0].UploadId], "device_not_active", CancellationToken.None);

        Assert.Equal(1, marked);
        var status = await StatusAsync(db, registered[0].UploadId);
        Assert.Equal("Finalizing", status!.State);
        Assert.True(status.CancelRequested);
        Assert.True(db.Staging.Exists(staging.Value));
    }

    [Fact]
    public async Task Queries_return_the_status_and_the_last_activity_of_a_correlation()
    {
        await using var db = await fixture.CreateAsync();
        var correlation = Guid.NewGuid();
        var registered = await RegisterAsync(db, false, IngestData.Grant(correlation, "a"), IngestData.Grant(correlation, "b"));
        await using var scope = db.Scope();
        var queries = scope.ServiceProvider.GetRequiredService<IIngestQueries>();

        var many = await queries.GetManyAsync(registered.Select(r => r.UploadId).ToArray(), CancellationToken.None);
        var last = await queries.GetLastActivityAsync(correlation, CancellationToken.None);

        Assert.Equal(2, many.Count);
        Assert.All(many, s => Assert.Equal(correlation, s.CorrelationId));
        Assert.Equal(IngestData.Now, last);
        Assert.Null(await queries.GetAsync("does-not-exist", CancellationToken.None));
    }
}
