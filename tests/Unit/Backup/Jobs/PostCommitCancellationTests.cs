using Xunit;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Once the change is committed, the cancellation of the request cannot lose the audit, the events or the answer.</summary>
public sealed class PostCommitCancellationTests
{
    private sealed class CancellingUnitOfWork(bool beforeCommit = false) : IBackupUnitOfWork
    {
        private readonly CancellationTokenSource _source = new();
        private bool _committed;

        public CancellationToken Token => _source.Token;

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
        {
            if (beforeCommit)
                await _source.CancelAsync();
            ct.ThrowIfCancellationRequested();
            var result = await work(ct);
            if (!_committed)
            {
                _committed = true;
                await _source.CancelAsync();
            }
            return result;
        }
    }

    private static CancellingUnitOfWork Cancelling(JobWorld w, bool beforeCommit = false)
    {
        var uow = new CancellingUnitOfWork(beforeCommit);
        w.UnitOfWork = uow;
        return uow;
    }

    private static BackupRun ActiveRun(JobWorld w, BackupJob job)
    {
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, JobWorld.Now.AddHours(-1));
        w.Runs.Stored.Add(run);
        return run;
    }

    [Fact]
    public async Task Create_cancelled_after_the_commit_succeeds_and_audits()
    {
        var w = new JobWorld { ExistingRoot = Guid.NewGuid() };
        var uow = Cancelling(w);

        var outcome = await w.Create().ExecuteAsync(w.Pwa, w.Command(), null, uow.Token);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(BackupAuditActions.JobCreated, Assert.Single(w.Audit.Records).Action);
    }

    [Fact]
    public async Task Update_cancelled_after_the_commit_succeeds_and_audits()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var uow = Cancelling(w);
        var update = new UpdateJob(w.Support(), w.Jobs, uow, w.Lock);

        var outcome = await update.ExecuteAsync(w.Pwa, job.Id.Value, 1, w.Command("Nuevo").Definition, null, uow.Token);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(BackupAuditActions.JobUpdated, Assert.Single(w.Audit.Records).Action);
    }

    [Fact]
    public async Task Delete_cancelled_after_the_commit_succeeds_audits_and_finishes_the_active_Run()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = ActiveRun(w, job);
        var uow = Cancelling(w);

        var outcome = await w.Manage().DeleteAsync(w.Pwa, job.Id.Value, null, uow.Token);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal([BackupAuditActions.JobDeleted, BackupAuditActions.RunFinished], w.Audit.Records.Select(r => r.Action));
        Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published));
        Assert.NotNull(run.CleanupCompletedAt);
    }

    [Fact]
    public async Task Cancel_of_a_Run_cancelled_after_the_commit_succeeds_audits_and_publishes()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = ActiveRun(w, job);
        var uow = Cancelling(w);
        var superadmin = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);

        var outcome = await w.Cancel().CancelAsync(superadmin, run.Id.Value, false, null, uow.Token);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal([BackupAuditActions.RunFinished, BackupAuditActions.RunCancelledBySuperadmin], w.Audit.Records.Select(r => r.Action));
        Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published));
        Assert.NotNull(run.CleanupCompletedAt);
    }

    [Fact]
    public async Task Delete_cancelled_before_the_commit_leaves_nothing()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var uow = Cancelling(w, beforeCommit: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => w.Manage().DeleteAsync(w.Pwa, job.Id.Value, null, uow.Token));

        Assert.False(job.IsDeleted);
        Assert.Empty(w.Audit.Records);
        Assert.Empty(w.Events.Published);
    }
}
