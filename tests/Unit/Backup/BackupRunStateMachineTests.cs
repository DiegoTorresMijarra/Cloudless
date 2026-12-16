using CsCheck;
using DeviceCloud.Backup.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0104, domain layer: the state machine of a Run (backup.md section 2.3). Terminal states are never left.</summary>
public class BackupRunStateMachineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly UserId Owner = UserId.New();

    private static BackupJob NewJob(DeleteMode mode = DeleteMode.Keep)
    {
        var job = BackupJob.Create(new NewBackupJob(BackupJobId.New(), DeviceId.New(), Owner, "Fotos", "FOTOS", SpaceId.New(), NodeId.New(), NodeId.New(),
            Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep, JobFilters.None,
            [JobSource.Create("DCIM", "DCIM", "/storage/DCIM")], true, Owner, T0));
        if (mode != DeleteMode.Keep) job.ChangeDeleteMode(Owner, mode, T0);
        return job;
    }

    private static BackupRun Open(DeleteMode mode = DeleteMode.Keep) => BackupRun.Open(BackupRunId.New(), NewJob(mode), RunTrigger.Scheduled, 1, T0);

    private static BackupRun Uploading()
    {
        var run = Open();
        run.BeginClosing(T0.AddMinutes(1));
        run.BeginLinking(T0.AddMinutes(2));
        run.ActivateUploads(T0.AddMinutes(3));
        return run;
    }

    private static void Code(string code, Action act) => Assert.Equal(code, Assert.Throws<BackupDomainException>(act).Code);

    [Fact]
    public void Open_snapshots_the_job_and_starts_in_planning_open()
    {
        var job = NewJob(DeleteMode.Propagate);
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Manual, 1, T0);
        Assert.Equal(RunState.Planning, run.State);
        Assert.Equal(PlanPhase.Open, run.PlanPhase);
        Assert.Equal(RunTrigger.Manual, run.Trigger);
        Assert.Equal(job.Id, run.JobId);
        Assert.Equal(job.DeviceId, run.DeviceId);
        Assert.Equal(job.OwnerUserId, run.UserId);
        Assert.Equal(job.SpaceId, run.SpaceId);
        Assert.Equal(job.DeviceRootNodeId, run.DeviceRootNodeId);
        Assert.Equal(job.Revision, run.JobRevision);
        Assert.Equal(DeleteMode.Propagate, run.DeleteModeSnapshot);
        Assert.Equal(1, run.ProtocolVersion);
        Assert.Equal(T0, run.StartedAt);
        Assert.Equal(T0, run.LastActivityAt);
        Assert.Null(run.FinishedAt);
        Assert.Null(run.EndReason);
        Assert.True(run.IsActive);
        Assert.False(run.IsTerminal);
    }

    [Fact]
    public void A_later_change_of_the_job_does_not_alter_the_snapshot()
    {
        var job = NewJob();
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, T0);
        job.ChangeDeleteMode(Owner, DeleteMode.Propagate, T0.AddMinutes(1));
        Assert.Equal(DeleteMode.Keep, run.DeleteModeSnapshot);
        Assert.Equal(1, run.JobRevision);
    }

    [Fact]
    public void The_happy_path_goes_planning_open_closing_linking_uploading_completed()
    {
        var run = Open();
        run.BeginClosing(T0.AddMinutes(1));
        Assert.Equal((RunState.Planning, PlanPhase.Closing), (run.State, run.PlanPhase));
        run.BeginLinking(T0.AddMinutes(2));
        Assert.Equal((RunState.Planning, PlanPhase.Linking), (run.State, run.PlanPhase));
        run.ActivateUploads(T0.AddMinutes(3));
        Assert.Equal((RunState.Uploading, PlanPhase.Done), (run.State, run.PlanPhase));
        run.Complete(hasErrors: false, T0.AddMinutes(4));
        Assert.Equal(RunState.Completed, run.State);
        Assert.Equal(T0.AddMinutes(4), run.FinishedAt);
        Assert.Null(run.EndReason);
        Assert.True(run.IsTerminal);
        Assert.False(run.IsActive);
    }

    [Fact]
    public void Complete_with_errors_ends_in_completed_with_errors()
    {
        var run = Uploading();
        run.Complete(hasErrors: true, T0.AddMinutes(9));
        Assert.Equal(RunState.CompletedWithErrors, run.State);
    }

    [Fact]
    public void Phases_cannot_be_skipped()
    {
        var run = Open();
        Code(BackupErrorCodes.InvalidRunTransition, () => run.BeginLinking(T0));
        Code(BackupErrorCodes.InvalidRunTransition, () => run.ActivateUploads(T0));
        run.BeginClosing(T0);
        Code(BackupErrorCodes.InvalidRunTransition, () => run.BeginClosing(T0));
        Code(BackupErrorCodes.InvalidRunTransition, () => run.ActivateUploads(T0));
        Assert.Equal(PlanPhase.Closing, run.PlanPhase);
    }

    [Fact]
    public void Complete_while_planning_is_plan_not_finished_and_the_state_is_unchanged()
    {
        var run = Open();
        Code(BackupErrorCodes.PlanNotFinished, () => run.Complete(false, T0));
        run.BeginClosing(T0);
        Code(BackupErrorCodes.PlanNotFinished, () => run.Complete(false, T0));
        Assert.Equal(RunState.Planning, run.State);
        Assert.Null(run.FinishedAt);
    }

    [Theory]
    [InlineData("quota_exceeded")]
    [InlineData("space_deleting")]
    public void Planning_closing_can_fail_with_quota_exceeded_or_space_deleting(string reason)
    {
        var run = Open();
        run.BeginClosing(T0);
        run.Fail(reason, T0.AddMinutes(1));
        Assert.Equal(RunState.Failed, run.State);
        Assert.Equal(reason, run.EndReason);
        Assert.Equal(T0.AddMinutes(1), run.FinishedAt);
    }

    [Fact]
    public void Quota_exceeded_is_only_valid_from_planning_closing()
    {
        Code(BackupErrorCodes.InvalidRunTransition, () => Uploading().Fail(EndReasons.QuotaExceeded, T0));
        Code(BackupErrorCodes.InvalidRunTransition, () => Open().Fail(EndReasons.QuotaExceeded, T0));
    }

    [Theory]
    [InlineData("device_relink_required")]
    [InlineData("agent_reported_failure")]
    public void Failure_reasons_end_in_failed_from_any_active_state(string reason)
    {
        var a = Open();
        a.Fail(reason, T0.AddMinutes(1));
        Assert.Equal((RunState.Failed, reason), (a.State, a.EndReason));
        var b = Uploading();
        b.Fail(reason, T0.AddMinutes(5));
        Assert.Equal((RunState.Failed, reason), (b.State, b.EndReason));
    }

    [Theory]
    [InlineData("user_stopped")]
    [InlineData("cancelled_by_superadmin")]
    [InlineData("job_deleted")]
    [InlineData("device_revoked")]
    [InlineData("user_deactivated")]
    public void Cancellation_reasons_end_in_cancelled(string reason)
    {
        var run = Uploading();
        run.Cancel(reason, T0.AddMinutes(7));
        Assert.Equal((RunState.Cancelled, reason, T0.AddMinutes(7)), (run.State, run.EndReason, run.FinishedAt));
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("max_duration")]
    [InlineData("reservation_released")]
    [InlineData("server_restored")]
    public void Abandonment_reasons_end_in_abandoned(string reason)
    {
        var run = Open();
        run.Abandon(reason, T0.AddHours(1));
        Assert.Equal((RunState.Abandoned, reason), (run.State, run.EndReason));
    }

    [Fact]
    public void A_reason_in_the_wrong_category_is_rejected_and_the_state_is_unchanged()
    {
        var run = Uploading();
        Code(BackupErrorCodes.InvalidRunTransition, () => run.Cancel(EndReasons.MaxDuration, T0));
        Code(BackupErrorCodes.InvalidRunTransition, () => run.Abandon(EndReasons.UserStopped, T0));
        Code(BackupErrorCodes.InvalidRunTransition, () => run.Fail("made_up", T0));
        Assert.Equal(RunState.Uploading, run.State);
    }

    [Theory]
    [InlineData("quota_exceeded", RunState.Failed)]
    [InlineData("space_deleting", RunState.Failed)]
    [InlineData("device_relink_required", RunState.Failed)]
    [InlineData("agent_reported_failure", RunState.Failed)]
    [InlineData("user_stopped", RunState.Cancelled)]
    [InlineData("cancelled_by_superadmin", RunState.Cancelled)]
    [InlineData("job_deleted", RunState.Cancelled)]
    [InlineData("device_revoked", RunState.Cancelled)]
    [InlineData("user_deactivated", RunState.Cancelled)]
    [InlineData("inactive", RunState.Abandoned)]
    [InlineData("max_duration", RunState.Abandoned)]
    [InlineData("reservation_released", RunState.Abandoned)]
    [InlineData("server_restored", RunState.Abandoned)]
    public void The_end_reason_catalogue_maps_to_the_documented_state(string reason, RunState expected)
    {
        Assert.Equal(expected, EndReasons.StateOf(reason));
    }

    [Fact]
    public void An_unknown_end_reason_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => EndReasons.StateOf("nope"));
    }

    [Fact]
    public void TouchActivity_moves_last_activity_forward_only_while_active()
    {
        var run = Open();
        run.TouchActivity(T0.AddMinutes(5));
        Assert.Equal(T0.AddMinutes(5), run.LastActivityAt);
        run.TouchActivity(T0.AddMinutes(2));
        Assert.Equal(T0.AddMinutes(5), run.LastActivityAt);
        run.Cancel(EndReasons.UserStopped, T0.AddMinutes(6));
        Code(BackupErrorCodes.RunNotActive, () => run.TouchActivity(T0.AddMinutes(9)));
    }

    [Fact]
    public void Every_operation_on_a_terminal_run_is_run_not_active_and_changes_nothing()
    {
        var run = Uploading();
        run.Complete(false, T0.AddMinutes(4));
        Action[] ops =
        [
            () => run.BeginClosing(T0), () => run.BeginLinking(T0), () => run.ActivateUploads(T0), () => run.Complete(true, T0),
            () => run.Fail(EndReasons.AgentReportedFailure, T0), () => run.Cancel(EndReasons.UserStopped, T0),
            () => run.Abandon(EndReasons.Inactive, T0), () => run.TouchActivity(T0),
        ];
        foreach (var op in ops) Code(BackupErrorCodes.RunNotActive, op);
        Assert.Equal((RunState.Completed, T0.AddMinutes(4), (string?)null), (run.State, run.FinishedAt, run.EndReason));
    }

    [Fact]
    public void Property_a_terminal_state_never_changes_under_any_sequence_of_operations()
    {
        var cases = int.TryParse(Environment.GetEnvironmentVariable("DC_PROPERTY_CASES"), out var n) && n > 0 ? n : 300;
        var seed = Environment.GetEnvironmentVariable("DC_PROPERTY_SEED") is { Length: > 0 } s ? s : null;
        Gen.Int[0, 11].List[1, 25].Sample(ops =>
        {
            var run = Open();
            var minute = 0;
            foreach (var op in ops)
            {
                var wasTerminal = run.IsTerminal;
                var (state, reason, finished) = (run.State, run.EndReason, run.FinishedAt);
                var at = T0.AddMinutes(++minute);
                try
                {
                    switch (op)
                    {
                        case 0: run.BeginClosing(at); break;
                        case 1: run.BeginLinking(at); break;
                        case 2: run.ActivateUploads(at); break;
                        case 3: run.Complete(false, at); break;
                        case 4: run.Complete(true, at); break;
                        case 5: run.Fail(EndReasons.AgentReportedFailure, at); break;
                        case 6: run.Fail(EndReasons.QuotaExceeded, at); break;
                        case 7: run.Cancel(EndReasons.UserStopped, at); break;
                        case 8: run.Abandon(EndReasons.Inactive, at); break;
                        case 9: run.TouchActivity(at); break;
                        case 10: run.Cancel(EndReasons.JobDeleted, at); break;
                        default: run.Abandon(EndReasons.MaxDuration, at); break;
                    }
                }
                catch (BackupDomainException) { }
                if (wasTerminal) Assert.Equal((state, reason, finished), (run.State, run.EndReason, run.FinishedAt));
                Assert.Equal(run.IsTerminal, run.FinishedAt is not null);
                Assert.Equal(run.IsTerminal, run.State is RunState.Completed or RunState.CompletedWithErrors or RunState.Failed or RunState.Cancelled or RunState.Abandoned);
            }
        }, iter: cases, seed: seed);
    }
}
