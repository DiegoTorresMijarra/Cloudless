using DeviceCloud.Backup.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0104, domain layer: the aggregate BackupJob (backup.md sections 2.2 and 2.4), its invariants and who may change it.</summary>
public class BackupJobTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly UserId Owner = UserId.New();
    private static readonly UserId Other = UserId.New();

    private static JobSource Source(string name, string? normalized = null) =>
        JobSource.Create(name, normalized ?? name.ToUpperInvariant(), "/storage/" + name);

    private static NewBackupJob Spec(IReadOnlyList<JobSource>? sources = null, bool enabled = true) =>
        new(BackupJobId.New(), DeviceId.New(), Owner, "Fotos", "FOTOS", SpaceId.New(), NodeId.New(), NodeId.New(),
            Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep, JobFilters.None, sources ?? [Source("DCIM")], enabled, Owner, T0);

    private static BackupJob NewJob(IReadOnlyList<JobSource>? sources = null, bool enabled = true) => BackupJob.Create(Spec(sources, enabled));

    private static void Code(string code, Action act) => Assert.Equal(code, Assert.Throws<BackupDomainException>(act).Code);

    private static JobEdit SameAs(BackupJob j, string? name = null, bool? enabled = null) =>
        new(name ?? j.Name, name?.ToUpperInvariant() ?? j.NormalizedName, j.Schedule, j.Filters, j.DeleteMode, [.. j.Sources], enabled, null);

    [Fact]
    public void Edit_bumps_the_revision_once_however_many_fields_change()
    {
        var job = NewJob();
        var changed = job.Edit(Owner, SameAs(job, "Otro", enabled: false) with { DeleteMode = DeleteMode.Keep, Sources = [Source("A"), Source("B")] }, T0.AddMinutes(1));
        Assert.True(changed);
        Assert.Equal(2, job.Revision);
        Assert.Equal("Otro", job.Name);
        Assert.False(job.Enabled);
        Assert.Equal(2, job.Sources.Count);
    }

    [Fact]
    public void Edit_without_changes_keeps_the_revision()
    {
        var job = NewJob();
        Assert.False(job.Edit(Owner, SameAs(job), T0.AddMinutes(1)));
        Assert.Equal(1, job.Revision);
        Assert.Equal(T0, job.UpdatedAt);
    }

    [Fact]
    public void Edit_by_someone_else_is_refused_and_leaves_the_Job_untouched()
    {
        var job = NewJob();
        Assert.Throws<BackupDomainException>(() => job.Edit(Other, SameAs(job, "X"), T0.AddMinutes(1)));
        Assert.Equal("Fotos", job.Name);
        Assert.Equal(1, job.Revision);
    }

    [Fact]
    public void Create_a_valid_job_starts_at_revision_one_with_audit_fields()
    {
        var spec = Spec();
        var job = BackupJob.Create(spec);
        Assert.Equal(spec.Id, job.Id);
        Assert.Equal(spec.DeviceId, job.DeviceId);
        Assert.Equal(Owner, job.OwnerUserId);
        Assert.Equal("Fotos", job.Name);
        Assert.Equal("FOTOS", job.NormalizedName);
        Assert.Equal(1, job.Revision);
        Assert.True(job.Enabled);
        Assert.Equal(T0, job.CreatedAt);
        Assert.Equal(T0, job.UpdatedAt);
        Assert.Equal(Owner, job.CreatedByUserId);
        Assert.Equal(Owner, job.UpdatedByUserId);
        Assert.False(job.IsDeleted);
        Assert.Null(job.DeletedAt);
        Assert.Null(job.RunRequestedAt);
        Assert.Null(job.LastSuccessfulRunAt);
        Assert.Null(job.OverdueSince);
        Assert.Single(job.Sources);
    }

    [Fact]
    public void Two_sources_with_the_same_normalized_name_are_source_name_taken()
    {
        Code(BackupErrorCodes.SourceNameTaken, () => NewJob([Source("Fotos", "FOTOS"), Source("FOTOS", "FOTOS")]));
    }

    [Fact]
    public void A_job_without_sources_is_invalid_name()
    {
        Code(BackupErrorCodes.InvalidName, () => NewJob([]));
    }

    [Fact]
    public void Twenty_sources_are_the_limit_and_twenty_one_is_too_many_sources()
    {
        var ok = Enumerable.Range(0, 20).Select(i => Source("S" + i)).ToList();
        Assert.Equal(20, NewJob(ok).Sources.Count);
        Code(BackupErrorCodes.TooManySources, () => NewJob(ok.Append(Source("S20")).ToList()));
    }

    [Fact]
    public void The_source_limit_is_a_setting()
    {
        var three = Enumerable.Range(0, 3).Select(i => Source("S" + i)).ToList();
        Code(BackupErrorCodes.TooManySources, () => BackupJob.Create(Spec(three), new JobLimits(MaxSourcesPerJob: 2)));
    }

    [Fact]
    public void Every_mutator_by_a_non_owner_is_not_owner_and_leaves_the_revision_unchanged()
    {
        var job = NewJob();
        var later = T0.AddMinutes(5);
        Action[] mutators =
        [
            () => job.Rename(Other, "x", "X", later),
            () => job.ChangeSchedule(Other, Schedule.Interval(30, "UTC"), later),
            () => job.ChangeFilters(Other, JobFilters.None, later),
            () => job.ChangeDeleteMode(Other, DeleteMode.Propagate, later),
            () => job.ReplaceSources(Other, [Source("A")], later),
            () => job.ChangeTarget(Other, SpaceId.New(), NodeId.New(), NodeId.New(), later),
            () => job.Disable(Other, later),
            () => job.Enable(Other, later),
            () => job.RequestRun(Other, later),
            () => job.Delete(Other, later),
        ];
        foreach (var m in mutators) Code(BackupErrorCodes.NotOwner, m);
        Assert.Equal(1, job.Revision);
        Assert.Equal("Fotos", job.Name);
        Assert.Equal(T0, job.UpdatedAt);
        Assert.False(job.IsDeleted);
        Assert.True(job.Enabled);
    }

    [Fact]
    public void Each_owner_change_bumps_the_revision_by_one_and_stamps_the_audit_fields()
    {
        var job = NewJob();
        var t = T0.AddMinutes(1);
        job.Rename(Owner, "Mis fotos", "MIS FOTOS", t);
        Assert.Equal(("Mis fotos", "MIS FOTOS", 2), (job.Name, job.NormalizedName, job.Revision));
        Assert.Equal(t, job.UpdatedAt);
        Assert.Equal(Owner, job.UpdatedByUserId);

        job.ChangeSchedule(Owner, Schedule.Cron("0 3 * * *", "Europe/Madrid"), t);
        Assert.Equal(ScheduleKind.Cron, job.Schedule.Kind);
        Assert.Equal(3, job.Revision);

        var filters = JobFilters.Create(exclude: ["*.tmp"]);
        job.ChangeFilters(Owner, filters, t);
        Assert.Equal(filters, job.Filters);
        Assert.Equal(4, job.Revision);

        job.ChangeDeleteMode(Owner, DeleteMode.Propagate, t);
        Assert.Equal(DeleteMode.Propagate, job.DeleteMode);
        Assert.Equal(5, job.Revision);

        job.ReplaceSources(Owner, [Source("A"), Source("B")], t);
        Assert.Equal(2, job.Sources.Count);
        Assert.Equal(6, job.Revision);

        var space = SpaceId.New();
        var folder = NodeId.New();
        var root = NodeId.New();
        job.ChangeTarget(Owner, space, folder, root, t);
        Assert.Equal((space, folder, root, 7), (job.SpaceId, job.TargetFolderNodeId, job.DeviceRootNodeId, job.Revision));
    }

    [Fact]
    public void Replacing_the_sources_validates_the_new_set_and_keeps_the_old_one_on_failure()
    {
        var job = NewJob();
        Code(BackupErrorCodes.SourceNameTaken, () => job.ReplaceSources(Owner, [Source("A", "X"), Source("B", "X")], T0.AddMinutes(1)));
        Assert.Equal("DCIM", Assert.Single(job.Sources).Name);
        Assert.Equal(1, job.Revision);
    }

    [Fact]
    public void Enable_and_disable_are_idempotent_but_change_the_revision_only_when_the_state_changes()
    {
        var job = NewJob();
        job.Disable(Owner, T0.AddMinutes(1));
        Assert.False(job.Enabled);
        Assert.Equal(2, job.Revision);
        job.Disable(Owner, T0.AddMinutes(2));
        Assert.Equal(2, job.Revision);
        job.Enable(Owner, T0.AddMinutes(3));
        Assert.True(job.Enabled);
        Assert.Equal(3, job.Revision);
        job.Enable(Owner, T0.AddMinutes(4));
        Assert.Equal(3, job.Revision);
    }

    [Fact]
    public void A_job_can_be_created_disabled()
    {
        Assert.False(NewJob(enabled: false).Enabled);
    }

    [Fact]
    public void RequestRun_marks_the_request_and_the_system_consumes_it()
    {
        var job = NewJob();
        job.RequestRun(Owner, T0.AddMinutes(2));
        Assert.Equal(T0.AddMinutes(2), job.RunRequestedAt);
        job.ConsumeRunRequest();
        Assert.Null(job.RunRequestedAt);
    }

    [Fact]
    public void System_calls_do_not_bump_the_revision()
    {
        var job = NewJob();
        job.RequestRun(Owner, T0.AddMinutes(1));
        var rev = job.Revision;
        job.ConsumeRunRequest();
        job.MarkOverdue(T0.AddHours(3));
        Assert.Equal(T0.AddHours(3), job.OverdueSince);
        job.RecordSuccessfulRun(T0.AddHours(4));
        Assert.Equal(T0.AddHours(4), job.LastSuccessfulRunAt);
        Assert.Null(job.OverdueSince);
        Assert.Equal(rev, job.Revision);
    }

    [Fact]
    public void Delete_is_soft_and_a_deleted_job_rejects_further_changes()
    {
        var job = NewJob();
        var t = T0.AddMinutes(9);
        job.Delete(Owner, t);
        Assert.True(job.IsDeleted);
        Assert.Equal(t, job.DeletedAt);
        Assert.False(job.Enabled);
        Code(BackupErrorCodes.NotOwner, () => job.Rename(Owner, "x", "X", t));
    }
}
