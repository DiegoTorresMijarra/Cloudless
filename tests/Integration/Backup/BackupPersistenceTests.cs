using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Backup.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Backup.BackupData;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0106: migrations and repositories of the backup schema (backup.md sections 2, 3.1 and 6.14).</summary>
public sealed class BackupPersistenceTests(BackupDatabaseFixture fixture) : IClassFixture<BackupDatabaseFixture>
{
    [Fact]
    public async Task The_migration_creates_the_backup_schema_with_its_tables_and_its_own_history_table()
    {
        await using var db = await fixture.CreateAsync();

        foreach (var table in new[] { "backup_jobs", "job_sources", "backup_runs", "backup_run_batches", "backup_run_entries", "run_issues",
                     "pending_deletions", "pending_deletion_items", "device_backup_states", "backup_maintenance_runs", "__ef_migrations_history" })
            Assert.NotNull(await db.ScalarAsync<string?>($"SELECT to_regclass('backup.{table}')::text"));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'"));
    }

    [Fact]
    public async Task A_job_round_trips_with_its_schedule_filters_and_sources()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob(sources: [Source("DCIM"), Source("Docs")]);
        await AddJobAsync(db, job);

        await using var scope = db.Scope();
        var loaded = (await scope.ServiceProvider.GetRequiredService<IBackupJobRepository>().GetAsync(job.Id, CancellationToken.None))!;

        Assert.Equal(job.Name, loaded.Name);
        Assert.Equal(job.Schedule, loaded.Schedule);
        Assert.Equal(job.Filters, loaded.Filters);
        Assert.Equal(job.DeviceRootNodeId, loaded.DeviceRootNodeId);
        Assert.Equal(["DCIM", "Docs"], loaded.Sources.Select(s => s.Name));
        Assert.Equal(job.Revision, loaded.Revision);
    }

    // Escenario: una sola Ejecución activa por Job
    [Fact]
    public async Task A_job_with_an_active_run_answers_AlreadyActive_and_inserts_nothing()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob();
        await AddJobAsync(db, job);
        var first = NewRun(job);
        var second = NewRun(job);

        await using var scope = db.Scope();
        var runs = scope.ServiceProvider.GetRequiredService<IBackupRunRepository>();
        Assert.True((await runs.TryAddAsync(first, CancellationToken.None)).Inserted);
        var result = await runs.TryAddAsync(second, CancellationToken.None);

        Assert.False(result.Inserted);
        Assert.Equal(first.Id, result.Existing!.Id);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM backup.backup_runs"));
    }

    // Escenario: dos TryAddAsync concurrentes -> exactamente una inserta; la otra recibe AlreadyActive con esa Ejecución
    [Fact]
    public async Task Two_concurrent_TryAddAsync_insert_exactly_one_and_the_other_gets_that_run()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob();
        await AddJobAsync(db, job);
        var first = NewRun(job);
        var second = NewRun(job);
        var firstInserted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = 0;
        db.Hook.OnLock = async (point, _, ct) =>
        {
            if (point != BackupLockPoints.Insert || Interlocked.Increment(ref paused) != 1) return;
            firstInserted.SetResult();
            await release.Task.WaitAsync(ct);
        };

        async Task<RunInsertResult> Add(BackupRun run)
        {
            await using var scope = db.Scope();
            return await scope.ServiceProvider.GetRequiredService<IBackupUnitOfWork>().ExecuteAsync(
                ct => scope.ServiceProvider.GetRequiredService<IBackupRunRepository>().TryAddAsync(run, ct), CancellationToken.None);
        }

        var t1 = Add(first);
        await firstInserted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var t2 = Add(second);
        await db.WaitForBlockedBackendAsync(); // the second insert waits on the unique index
        release.SetResult();
        var results = await Task.WhenAll(t1, t2);

        Assert.True(results[0].Inserted);
        Assert.False(results[1].Inserted);
        Assert.Equal(first.Id, results[1].Existing!.Id);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM backup.backup_runs"));
    }

    [Fact]
    public async Task A_finished_run_does_not_block_the_next_one()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob();
        await AddJobAsync(db, job);
        var first = NewRun(job);
        await using var scope = db.Scope();
        var runs = scope.ServiceProvider.GetRequiredService<IBackupRunRepository>();
        await runs.TryAddAsync(first, CancellationToken.None);
        first.Cancel(EndReasons.UserStopped, Now.AddMinutes(1));
        await runs.UpdateAsync(first, CancellationToken.None);

        Assert.True((await runs.TryAddAsync(NewRun(job, Now.AddMinutes(2)), CancellationToken.None)).Inserted);
        Assert.Null((await runs.GetAsync(first.Id, CancellationToken.None))!.PendingDeletionId);
        Assert.Equal(RunState.Cancelled, (await runs.GetAsync(first.Id, CancellationToken.None))!.State);
    }

    // Escenario: fuentes de dos Jobs en la misma raíz de Dispositivo
    [Fact]
    public async Task Sources_of_two_jobs_in_the_same_device_root_collide_on_the_normalized_name()
    {
        await using var db = await fixture.CreateAsync();
        var device = DeviceId.New();
        var root = NodeId.New();
        await AddJobAsync(db, NewJob("Fotos", device, root, [Source("DCIM", "dcim")]));

        var ex = await Assert.ThrowsAsync<BackupUniqueViolationException>(() =>
            AddJobAsync(db, NewJob("Otras", device, root, [Source("dcim", "dcim")])));

        Assert.Equal("UX_job_sources_DeviceRootNodeId_NormalizedName", ex.Constraint);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM backup.backup_jobs"));
    }

    [Fact]
    public async Task A_deleted_job_frees_its_source_names_and_SourceNameTaken_sees_the_rest()
    {
        await using var db = await fixture.CreateAsync();
        var device = DeviceId.New();
        var root = NodeId.New();
        var job = NewJob("Fotos", device, root, [Source("DCIM", "dcim")]);
        await AddJobAsync(db, job);

        await using (var scope = db.Scope())
        {
            var jobs = scope.ServiceProvider.GetRequiredService<IBackupJobRepository>();
            Assert.True(await jobs.SourceNameTakenAsync(device, root, "dcim", null, CancellationToken.None));
            Assert.False(await jobs.SourceNameTakenAsync(device, root, "dcim", job.Id, CancellationToken.None));
            var loaded = (await jobs.GetAsync(job.Id, CancellationToken.None))!;
            loaded.Delete(Owner, Now.AddMinutes(1));
            await jobs.UpdateAsync(loaded, CancellationToken.None);
            Assert.False(await jobs.SourceNameTakenAsync(device, root, "dcim", null, CancellationToken.None));
            Assert.Equal(0, await jobs.CountActiveByDeviceAsync(device, CancellationToken.None));
        }

        await AddJobAsync(db, NewJob("Fotos", device, root, [Source("DCIM", "dcim")]));
    }

    [Fact]
    public async Task Two_jobs_of_a_device_cannot_share_a_live_name()
    {
        await using var db = await fixture.CreateAsync();
        var device = DeviceId.New();
        await AddJobAsync(db, NewJob("Fotos", device));

        var ex = await Assert.ThrowsAsync<BackupUniqueViolationException>(() => AddJobAsync(db, NewJob("Fotos", device, sources: [Source("Other")])));
        Assert.Equal("UX_backup_jobs_DeviceId_NormalizedName", ex.Constraint);
    }

    [Fact]
    public async Task Updating_a_job_that_changed_meanwhile_throws_BackupConcurrencyException()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob();
        await AddJobAsync(db, job);
        await using var first = db.Scope();
        var repo1 = first.ServiceProvider.GetRequiredService<IBackupJobRepository>();
        var stale = (await repo1.GetAsync(job.Id, CancellationToken.None))!;
        await using (var second = db.Scope())
        {
            var repo2 = second.ServiceProvider.GetRequiredService<IBackupJobRepository>();
            var other = (await repo2.GetAsync(job.Id, CancellationToken.None))!;
            other.Delete(Owner, Now.AddMinutes(1));
            await repo2.UpdateAsync(other, CancellationToken.None);
        }
        stale.Delete(Owner, Now.AddMinutes(2));

        await Assert.ThrowsAsync<BackupConcurrencyException>(() => repo1.UpdateAsync(stale, CancellationToken.None));
    }

    // Escenario: un lote de 1000 entradas entra con UNA sentencia
    [Fact]
    public async Task A_batch_of_1000_entries_goes_in_with_one_statement_and_is_found_by_normalized_key()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob();
        await AddJobAsync(db, job);
        var run = NewRun(job);
        var batch = BatchId.New();
        var entries = Enumerable.Range(0, 1000).Select(i => Entry(run.Id, batch, i)).ToList();

        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IBackupRunRepository>().TryAddAsync(run, CancellationToken.None);
        var plan = scope.ServiceProvider.GetRequiredService<IRunPlanRepository>();
        db.Commands.Clear();
        await plan.AddBatchAsync(Batch(run.Id, batch, 1000), entries, CancellationToken.None);

        Assert.Single(db.Commands.Commands, c => c.Contains("backup_run_entries", StringComparison.Ordinal) && c.Contains("INSERT", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1000L, await db.ScalarAsync<long>("SELECT count(*) FROM backup.backup_run_entries"));
        var found = await plan.FindByKeysAsync(run.Id, entries.Select(e => e.NormalizedKey).ToList(), CancellationToken.None);
        Assert.Equal(1000, found.Count);
        Assert.Equal(entries[17].EntryId, found[entries[17].NormalizedKey].EntryId);
        var totals = await plan.GetTotalsAsync(run.Id, CancellationToken.None);
        Assert.Equal(new PlanTotals(1000, 1000, 0, entries.Sum(e => e.Size!.Value)), totals);
    }

    [Fact]
    public async Task The_same_normalized_key_twice_in_a_run_is_rejected_by_the_database()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob();
        await AddJobAsync(db, job);
        var run = NewRun(job);
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IBackupRunRepository>().TryAddAsync(run, CancellationToken.None);
        var plan = scope.ServiceProvider.GetRequiredService<IRunPlanRepository>();
        var batch = BatchId.New();
        var a = Entry(run.Id, batch, 1);
        var b = Entry(run.Id, batch, 2);
        b.NormalizedKey = a.NormalizedKey;

        var ex = await Assert.ThrowsAsync<BackupUniqueViolationException>(() => plan.AddBatchAsync(Batch(run.Id, batch, 2), [a, b], CancellationToken.None));
        Assert.Equal("UX_backup_run_entries_RunId_NormalizedKey", ex.Constraint);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM backup.backup_run_batches"));
    }

    [Fact]
    public async Task Entries_are_read_by_state_and_by_upload_and_updated()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob();
        await AddJobAsync(db, job);
        var run = NewRun(job);
        var batch = BatchId.New();
        var entries = Enumerable.Range(0, 5).Select(i => Entry(run.Id, batch, i)).ToList();
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IBackupRunRepository>().TryAddAsync(run, CancellationToken.None);
        var plan = scope.ServiceProvider.GetRequiredService<IRunPlanRepository>();
        await plan.AddBatchAsync(Batch(run.Id, batch, 5), entries, CancellationToken.None);

        var firstTwo = await plan.ListByStateAsync(run.Id, EntryState.Planned, 2, CancellationToken.None);
        Assert.Equal([0L, 1L], firstTwo.Select(e => e.Seq));
        firstTwo[0].State = EntryState.Uploading;
        firstTwo[0].UploadId = new UploadId("upload-1");
        await plan.UpdateEntriesAsync([firstTwo[0]], CancellationToken.None);

        var byUpload = (await plan.FindByUploadIdAsync(new UploadId("upload-1"), CancellationToken.None))!;
        Assert.Equal(firstTwo[0].EntryId, byUpload.EntryId);
        Assert.Equal(EntryState.Uploading, (await plan.GetEntryAsync(run.Id, firstTwo[0].EntryId, CancellationToken.None))!.State);
        Assert.Equal(4, (await plan.ListByStateAsync(run.Id, EntryState.Planned, 10, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task Issues_stop_at_the_maximum_per_run()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob();
        await AddJobAsync(db, job);
        var run = NewRun(job);
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IBackupRunRepository>().TryAddAsync(run, CancellationToken.None);
        var plan = scope.ServiceProvider.GetRequiredService<IRunPlanRepository>();
        RunIssue Issue(int i) => new() { RunId = run.Id, Seq = i, SourceName = "DCIM", RelativePath = $"f{i}", Code = "file_unreadable", Severity = IssueSeverity.Error, At = Now };

        Assert.Equal(3, await plan.AddIssuesAsync(run.Id, [Issue(1), Issue(2), Issue(3)], 3, CancellationToken.None));
        Assert.Equal(0, await plan.AddIssuesAsync(run.Id, [Issue(4)], 3, CancellationToken.None));
        Assert.Equal(3L, await db.ScalarAsync<long>("SELECT count(*) FROM backup.run_issues"));
    }

    // Limpieza (FK Restrict): el proceso de retención borra lotes y entradas de Ejecuciones terminales, no las activas ni la Ejecución.
    [Fact]
    public async Task Purge_deletes_the_plan_of_finished_runs_only_and_leaves_the_run()
    {
        await using var db = await fixture.CreateAsync();
        var jobA = NewJob("A");
        var jobB = NewJob("B", sources: [Source("Docs")]);
        await AddJobAsync(db, jobA);
        await AddJobAsync(db, jobB);
        var finished = NewRun(jobA);
        var active = NewRun(jobB);
        await using var scope = db.Scope();
        var runs = scope.ServiceProvider.GetRequiredService<IBackupRunRepository>();
        var plan = scope.ServiceProvider.GetRequiredService<IRunPlanRepository>();
        foreach (var run in new[] { finished, active })
        {
            await runs.TryAddAsync(run, CancellationToken.None);
            var batch = BatchId.New();
            await plan.AddBatchAsync(Batch(run.Id, batch, 3), Enumerable.Range(0, 3).Select(i => Entry(run.Id, batch, i)).ToList(), CancellationToken.None);
        }
        finished.Cancel(EndReasons.UserStopped, Now.AddMinutes(1));
        await runs.UpdateAsync(finished, CancellationToken.None);

        var removed = await plan.PurgeEntriesAsync(Now.AddDays(1), 100, CancellationToken.None);

        Assert.Equal(3, removed);
        Assert.Equal(0L, await db.ScalarAsync<long>($"SELECT count(*) FROM backup.backup_run_entries WHERE \"RunId\" = '{finished.Id.Value}'"));
        Assert.Equal(0L, await db.ScalarAsync<long>($"SELECT count(*) FROM backup.backup_run_batches WHERE \"RunId\" = '{finished.Id.Value}'"));
        Assert.Equal(3L, await db.ScalarAsync<long>($"SELECT count(*) FROM backup.backup_run_entries WHERE \"RunId\" = '{active.Id.Value}'"));
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM backup.backup_runs"));
    }

    [Fact]
    public async Task Only_one_pending_deletion_per_job_is_allowed()
    {
        await using var db = await fixture.CreateAsync();
        var job = NewJob();
        await AddJobAsync(db, job);
        var run = NewRun(job);
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IBackupRunRepository>().TryAddAsync(run, CancellationToken.None);
        var repo = scope.ServiceProvider.GetRequiredService<IPendingDeletionRepository>();
        PendingDeletion Pending() => new()
        {
            Id = PendingDeletionId.New(), JobId = job.Id, RunId = run.Id, DeviceId = job.DeviceId, UserId = Owner, State = PendingDeletionState.Pending,
            FileCount = 2, CreatedAt = Now, ExpiresAt = Now.AddDays(14),
        };
        PendingDeletionItem Item(PendingDeletion p, int seq) => new() { PendingDeletionId = p.Id, Seq = seq, NodeId = NodeId.New(), SourceName = "DCIM", RelativePath = $"f{seq}" };
        var first = Pending();
        await repo.AddAsync(first, [Item(first, 1), Item(first, 2)], CancellationToken.None);

        Assert.Equal(first.Id, (await repo.FindPendingByJobAsync(job.Id, CancellationToken.None))!.Id);
        Assert.Equal(first.Id, Assert.Single(await repo.ListPendingByJobsAsync([job.Id, BackupJobId.New()], CancellationToken.None)).Id);
        Assert.Empty(await repo.ListPendingByJobsAsync([BackupJobId.New()], CancellationToken.None));
        Assert.Empty(await repo.ListPendingByJobsAsync([], CancellationToken.None));
        Assert.Equal(2, (await repo.ListItemsAsync(first.Id, 0, 10, CancellationToken.None)).Count);
        var second = Pending();
        var ex = await Assert.ThrowsAsync<BackupUniqueViolationException>(() => repo.AddAsync(second, [Item(second, 1)], CancellationToken.None));
        Assert.Equal("UX_pending_deletions_JobId_Pending", ex.Constraint);
        Assert.Single(await ToListAsync(repo.ListExpiredAsync(Now.AddDays(15), CancellationToken.None)));
    }

    [Fact]
    public async Task The_device_contact_is_written_at_most_once_per_throttle()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();
        var store = scope.ServiceProvider.GetRequiredService<IDeviceBackupStateStore>();
        var device = DeviceId.New();
        var throttle = TimeSpan.FromSeconds(60);

        Assert.True(await store.TouchAsync(device, Owner, 1, null, Now, throttle, CancellationToken.None));
        Assert.False(await store.TouchAsync(device, Owner, 1, null, Now.AddSeconds(30), throttle, CancellationToken.None));
        Assert.True(await store.TouchAsync(device, Owner, 2, null, Now.AddSeconds(61), throttle, CancellationToken.None));

        var state = (await store.GetAsync(device, CancellationToken.None))!;
        Assert.Equal(Now.AddSeconds(61), state.LastContactAt);
        Assert.Equal(2, state.LastProtocolVersion);
    }

    [Fact]
    public async Task The_maintenance_lock_is_exclusive_per_kind()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();
        var gate = scope.ServiceProvider.GetRequiredService<IBackupMaintenanceLock>();

        await using var held = await gate.TryAcquireAsync(BackupMaintenanceKind.AbandonRuns, CancellationToken.None);
        Assert.NotNull(held);
        Assert.Null(await gate.TryAcquireAsync(BackupMaintenanceKind.AbandonRuns, CancellationToken.None));
        await using var other = await gate.TryAcquireAsync(BackupMaintenanceKind.PurgeRunEntries, CancellationToken.None);
        Assert.NotNull(other);
    }

    // Escenario: reintento ante 40P01
    [Fact]
    public async Task The_unit_of_work_retries_on_a_deadlock_and_runs_the_work_again()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();
        var attempts = 0;

        var result = await scope.ServiceProvider.GetRequiredService<IBackupUnitOfWork>().ExecuteAsync(ct =>
        {
            if (++attempts == 1)
                throw new PostgresException("forced", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected);
            return Task.FromResult(attempts);
        }, CancellationToken.None);

        Assert.Equal(2, result);
    }

    [Fact]
    public async Task The_unit_of_work_gives_up_with_backup_busy_when_the_retries_run_out()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();
        var attempts = 0;

        var ex = await Assert.ThrowsAsync<BackupBusyException>(() => scope.ServiceProvider.GetRequiredService<IBackupUnitOfWork>().ExecuteAsync<int>(ct =>
        {
            attempts++;
            throw new PostgresException("forced", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
        }, CancellationToken.None));

        Assert.Equal(3, attempts);
        Assert.Equal("backup_busy", BackupBusyException.Code);
        Assert.IsType<PostgresException>(ex.InnerException);
    }

    [Fact]
    public async Task A_failure_that_is_not_a_deadlock_is_not_retried()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();
        var attempts = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IBackupUnitOfWork>().ExecuteAsync<int>(ct =>
        {
            attempts++;
            throw new InvalidOperationException("boom");
        }, CancellationToken.None));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task A_nested_unit_of_work_just_runs_the_work_in_the_open_transaction()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();
        var uow = scope.ServiceProvider.GetRequiredService<IBackupUnitOfWork>();

        var result = await uow.ExecuteAsync(ct => uow.ExecuteAsync(c => Task.FromResult(7), ct), CancellationToken.None);

        Assert.Equal(7, result);
    }

    private static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source) list.Add(item);
        return list;
    }
}
