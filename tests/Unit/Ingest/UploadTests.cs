using Xunit;
using DeviceCloud.Ingest.Domain;

namespace DeviceCloud.Unit.Tests.Ingest;

using Upload = DeviceCloud.Ingest.Domain.Upload;

public class UploadTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    private static readonly string Hash = new('a', 64);

    internal static Upload NewUpload(bool ready = true, long size = 100, string path = "docs/a.txt") =>
        Upload.Register(new NewUpload(UploadId.New(), new DeviceId(Guid.NewGuid()), new UserId(Guid.NewGuid()),
            new CorrelationId(Guid.NewGuid()), "g1", new NodeId(Guid.NewGuid()), "docs", "a.txt", path, Hash, size, T0,
            ready ? new QuotaReservationId(Guid.NewGuid()) : null, 100, ready, T0));

    internal static Upload Receiving(long size = 100)
    {
        var u = NewUpload(size: size);
        Assert.Equal(CreateResourceOutcome.Created, u.BeginReceiving(TusResourceId.New(), StagingKey.New(), T0));
        return u;
    }

    internal static Upload Received()
    {
        var u = Receiving();
        Assert.Equal(Transition.Applied, u.RecordProgress(u.Size, T0));
        return u;
    }

    internal static (Upload Upload, FinalizeToken Token) Finalizing()
    {
        var u = Received(); var t = FinalizeToken.New();
        Assert.Equal(Transition.Applied, u.ClaimFinalization(t, T0, Lease));
        return (u, t);
    }

    [Fact]
    public void Ids_are_22_chars_base64url_and_unique()
    {
        var ids = Enumerable.Range(0, 200).Select(_ => UploadId.New().Value).ToList();
        Assert.All(ids, id => { Assert.Equal(22, id.Length); Assert.Matches("^[A-Za-z0-9_-]{22}$", id); });
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(22, TusResourceId.New().Value.Length);
        Assert.Equal(22, StagingKey.New().Value.Length);
        Assert.Equal(22, FinalizeToken.New().Value.Length);
    }

    [Fact]
    public void Register_starts_waiting_or_ready()
    {
        var waiting = NewUpload(ready: false);
        var ready = NewUpload(ready: true);
        Assert.Equal(UploadState.Waiting, waiting.State);
        Assert.Null(waiting.QuotaReservationId);
        Assert.Equal(UploadState.Ready, ready.State);
        Assert.Equal(0, ready.Offset);
        Assert.Equal(T0, ready.CreatedAt);
    }

    [Fact]
    public void Another_device_gets_not_found()
    {
        var u = NewUpload();
        Assert.Equal(OwnerCheck.Owned, u.CheckOwner(u.DeviceId!.Value));
        Assert.Equal(OwnerCheck.NotFound, u.CheckOwner(new DeviceId(Guid.NewGuid())));
    }

    private static TusMetadata Meta(Upload u) => new(u.CorrelationId.Value, u.NodePath, u.Sha256!, u.Size, u.SourceMTime, u.Size);

    [Fact]
    public void Matching_metadata_is_accepted()
    {
        var u = NewUpload();
        Assert.True(u.CheckMetadata(Meta(u)).IsMatch);
    }

    [Fact]
    public void Mtime_is_compared_at_millisecond_precision()
    {
        var u = NewUpload();
        Assert.True(u.CheckMetadata(Meta(u) with { MTime = T0.AddTicks(5) }).IsMatch);
        Assert.Equal("mtime", u.CheckMetadata(Meta(u) with { MTime = T0.AddMilliseconds(1) }).MismatchField);
    }

    [Fact]
    public void Size_mismatch_names_the_field()
    {
        var u = NewUpload(size: 100);
        Assert.Equal("size", u.CheckMetadata(Meta(u) with { Size = 101 }).MismatchField);
    }

    [Theory]
    [InlineData("runId")]
    [InlineData("nodePath")]
    [InlineData("sha256")]
    [InlineData("uploadLength")]
    [InlineData("nodePathCase")]
    public void Each_metadata_field_is_checked(string field)
    {
        var u = NewUpload();
        var m = field switch
        {
            "runId" => Meta(u) with { RunId = Guid.NewGuid() },
            "nodePath" => Meta(u) with { NodePath = "docs/b.txt" },
            "nodePathCase" => Meta(u) with { NodePath = "Docs/a.txt" },
            "sha256" => Meta(u) with { Sha256 = new string('b', 64) },
            _ => Meta(u) with { UploadLength = u.Size + 1 },
        };
        Assert.Equal(field == "nodePathCase" ? "nodePath" : field, u.CheckMetadata(m).MismatchField);
    }

    [Fact]
    public void Waiting_upload_cannot_create_the_resource()
    {
        var u = NewUpload(ready: false);
        Assert.Equal(CreateResourceOutcome.NotReady, u.BeginReceiving(TusResourceId.New(), StagingKey.New(), T0));
        Assert.Equal(UploadState.Waiting, u.State);
        Assert.Null(u.TusResourceId);
    }

    [Fact]
    public void Activate_moves_waiting_to_ready_with_the_reservation()
    {
        var u = NewUpload(ready: false); var q = new QuotaReservationId(Guid.NewGuid());
        Assert.Equal(Transition.Applied, u.Activate(q, T0.AddMinutes(1)));
        Assert.Equal(UploadState.Ready, u.State);
        Assert.Equal(q, u.QuotaReservationId);
        Assert.Equal(Transition.Rejected, Receiving().Activate(q, T0));
    }

    [Fact]
    public void Activate_without_a_reservation_moves_waiting_to_ready_with_none()
    {
        var u = NewUpload(ready: false, size: 0);
        Assert.Equal(Transition.Applied, u.Activate(null, T0.AddMinutes(1)));
        Assert.Equal(UploadState.Ready, u.State);
        Assert.Null(u.QuotaReservationId);
    }

    [Fact]
    public void A_ready_upload_may_be_registered_without_a_reservation()
    {
        var u = Upload.Register(new NewUpload(UploadId.New(), new DeviceId(Guid.NewGuid()), new UserId(Guid.NewGuid()), new CorrelationId(Guid.NewGuid()), "g",
            new NodeId(Guid.NewGuid()), "DCIM", "a.jpg", "/DCIM/a.jpg", new string('a', 64), 0, T0, null, 0, true, T0));
        Assert.Equal(UploadState.Ready, u.State);
    }

    [Fact]
    public void A_ready_upload_with_bytes_cannot_be_registered_without_a_reservation()
    {
        Assert.Throws<ArgumentException>(() => Upload.Register(new NewUpload(UploadId.New(), new DeviceId(Guid.NewGuid()), new UserId(Guid.NewGuid()), new CorrelationId(Guid.NewGuid()), "g",
            new NodeId(Guid.NewGuid()), "DCIM", "a.jpg", "/DCIM/a.jpg", new string('a', 64), 1, T0, null, 1, true, T0)));
    }

    [Fact]
    public void An_upload_with_bytes_cannot_be_activated_without_a_reservation()
    {
        var u = NewUpload(ready: false);
        Assert.Throws<ArgumentException>(() => u.Activate(null, T0));
        Assert.Equal(UploadState.Waiting, u.State);
    }

    [Fact]
    public void Creating_the_resource_moves_ready_to_receiving()
    {
        var u = NewUpload(); var r = TusResourceId.New(); var s = StagingKey.New();
        Assert.Equal(CreateResourceOutcome.Created, u.BeginReceiving(r, s, T0.AddMinutes(1)));
        Assert.Equal(UploadState.Receiving, u.State);
        Assert.Equal(r, u.TusResourceId);
        Assert.Equal(s, u.StagingKey);
        Assert.Equal(T0.AddMinutes(1), u.ResourceCreatedAt);
    }

    [Fact]
    public void Second_creation_reports_in_progress_and_terminal_reports_gone()
    {
        var u = Receiving();
        Assert.Equal(CreateResourceOutcome.InProgress, u.BeginReceiving(TusResourceId.New(), StagingKey.New(), T0));
        u.Cancel("x", T0);
        Assert.Equal(CreateResourceOutcome.Gone, u.BeginReceiving(TusResourceId.New(), StagingKey.New(), T0));
    }

    [Fact]
    public void Return_to_ready_clears_the_resource()
    {
        var u = Receiving();
        u.RecordProgress(10, T0);
        Assert.Equal(Transition.Applied, u.ReturnToReady(T0.AddHours(25)));
        Assert.Equal(UploadState.Ready, u.State);
        Assert.Null(u.TusResourceId);
        Assert.Null(u.StagingKey);
        Assert.Equal(0, u.Offset);
        Assert.Equal(Transition.Rejected, NewUpload().ReturnToReady(T0));
    }

    [Fact]
    public void Progress_reaching_the_size_moves_to_received()
    {
        var u = Receiving();
        Assert.Equal(Transition.Applied, u.RecordProgress(40, T0.AddMinutes(1)));
        Assert.Equal(UploadState.Receiving, u.State);
        Assert.Equal(40, u.Offset);
        Assert.Equal(T0.AddMinutes(1), u.LastActivityAt);
        u.RecordProgress(100, T0.AddMinutes(2));
        Assert.Equal(UploadState.Received, u.State);
        Assert.Equal(Transition.Rejected, u.RecordProgress(101, T0));
    }

    [Fact]
    public void Claim_takes_the_lease_from_received_or_pending_retry_only()
    {
        var u = Received(); var t = FinalizeToken.New();
        Assert.Equal(Transition.Applied, u.ClaimFinalization(t, T0, Lease));
        Assert.Equal(UploadState.Finalizing, u.State);
        Assert.Equal(t, u.FinalizeToken);
        Assert.Equal(T0 + Lease, u.FinalizeLeaseUntil);
        Assert.Equal(Transition.Rejected, u.ClaimFinalization(FinalizeToken.New(), T0, Lease));
        Assert.Equal(Transition.Rejected, Receiving().ClaimFinalization(FinalizeToken.New(), T0, Lease));

        Assert.Equal(Transition.Applied, u.MarkPendingRetry(t, UploadFailureCodes.StorageBusy, T0));
        Assert.Equal(UploadState.PendingRetry, u.State);
        Assert.Equal(Transition.Applied, u.ClaimFinalization(FinalizeToken.New(), T0.AddMinutes(1), Lease));
        Assert.Equal(UploadState.Finalizing, u.State);
    }

    [Fact]
    public void Renew_requires_the_current_token()
    {
        var (u, t) = Finalizing();
        Assert.Equal(Transition.Applied, u.RenewLease(t, T0.AddMinutes(3), Lease));
        Assert.Equal(T0.AddMinutes(8), u.FinalizeLeaseUntil);
        Assert.Equal(Transition.Rejected, u.RenewLease(FinalizeToken.New(), T0, Lease));
    }

    [Fact]
    public void Expired_lease_returns_to_received_or_fails_by_timeout()
    {
        var (u, _) = Finalizing();
        Assert.Equal(Transition.Rejected, u.RecoverExpiredLease(T0.AddMinutes(4), true));
        Assert.Equal(Transition.Applied, u.RecoverExpiredLease(T0.AddMinutes(6), true));
        Assert.Equal(UploadState.Received, u.State);
        Assert.Null(u.FinalizeToken);

        var (v, _) = Finalizing();
        Assert.Equal(Transition.Applied, v.RecoverExpiredLease(T0.AddMinutes(6), false));
        Assert.Equal(UploadState.Failed, v.State);
        Assert.Equal(UploadFailureCodes.FinalizeTimeout, v.FailureCode);
        Assert.NotNull(v.FinishedAt);
    }

    [Fact]
    public void Commit_records_the_result()
    {
        var (u, t) = Finalizing(); var node = new NodeId(Guid.NewGuid()); var ver = Guid.NewGuid();
        Assert.Equal(PreCommitCheck.Proceed, u.CheckBeforeCommit(t, T0));
        Assert.Equal(Transition.Applied, u.Commit(t, UploadResult.Created, ver, node, T0.AddMinutes(1), true));
        Assert.Equal(UploadState.Committed, u.State);
        Assert.Equal(UploadResult.Created, u.Result);
        Assert.Equal(ver, u.VersionId);
        Assert.Equal(node, u.NodeId);
        Assert.Equal(T0.AddMinutes(1), u.FinishedAt);
        Assert.Null(u.FinalizeToken);
    }

    [Fact]
    public void Terminal_outcomes_need_the_current_token()
    {
        var (u, _) = Finalizing(); var other = FinalizeToken.New();
        Assert.Equal(PreCommitCheck.LeaseLost, u.CheckBeforeCommit(other, T0));
        Assert.Equal(Transition.Rejected, u.Commit(other, UploadResult.Unchanged, null, new NodeId(Guid.NewGuid()), T0, true));
        Assert.Equal(Transition.Rejected, u.MarkHashMismatch(other, T0));
        Assert.Equal(Transition.Rejected, u.Fail(other, UploadFailureCodes.QuotaExceeded, T0));
        Assert.Equal(UploadState.Finalizing, u.State);
    }

    [Fact]
    public void Hash_mismatch_and_failure_are_terminal_with_their_code()
    {
        var (u, t) = Finalizing();
        Assert.Equal(Transition.Applied, u.MarkHashMismatch(t, T0));
        Assert.Equal(UploadState.HashMismatch, u.State);
        Assert.Equal(UploadFailureCodes.HashMismatch, u.FailureCode);

        var (v, t2) = Finalizing();
        Assert.Equal(Transition.Applied, v.Fail(t2, UploadFailureCodes.NameConflict, T0));
        Assert.Equal(UploadState.Failed, v.State);
        Assert.Equal(UploadFailureCodes.NameConflict, v.FailureCode);
    }

    [Fact]
    public void Cancel_before_finalizing_is_immediate()
    {
        foreach (var u in new[] { NewUpload(ready: false), NewUpload(), Receiving(), Received() })
        {
            Assert.Equal(CancelOutcome.Cancelled, u.Cancel(CancelReasons.GrantExpired, T0));
            Assert.Equal(UploadState.Cancelled, u.State);
            Assert.Equal(CancelReasons.GrantExpired, u.CancelReason);
            Assert.NotNull(u.FinishedAt);
        }
    }

    [Fact]
    public void Cancel_while_finalizing_only_requests_it()
    {
        var (u, t) = Finalizing();
        Assert.Equal(CancelOutcome.CancelRequested, u.Cancel("user", T0));
        Assert.Equal(UploadState.Finalizing, u.State);
        Assert.True(u.CancelRequested);
        Assert.Equal(PreCommitCheck.Cancelled, u.CheckBeforeCommit(t, T0));
        Assert.Equal(UploadState.Cancelled, u.State);
    }

    [Fact]
    public void Cancel_requested_never_commits_unless_the_precheck_had_passed()
    {
        var (u, t) = Finalizing();
        Assert.Equal(PreCommitCheck.Proceed, u.CheckBeforeCommit(t, T0));
        u.Cancel("user", T0);
        Assert.Equal(Transition.Applied, u.Commit(t, UploadResult.Created, Guid.NewGuid(), new NodeId(Guid.NewGuid()), T0, true));
        Assert.Equal(UploadState.Committed, u.State);

        var (v, t2) = Finalizing();
        v.Cancel("user", T0);
        Assert.Equal(Transition.Rejected, v.Commit(t2, UploadResult.Created, Guid.NewGuid(), new NodeId(Guid.NewGuid()), T0, false));
        Assert.NotEqual(UploadState.Committed, v.State);
    }

    [Fact]
    public void Terminal_states_have_no_exit()
    {
        var node = new NodeId(Guid.NewGuid());
        var factories = new Func<Upload>[]
        {
            () => { var (u, t) = Finalizing(); u.Commit(t, UploadResult.Created, Guid.NewGuid(), node, T0, true); return u; },
            () => { var (u, t) = Finalizing(); u.MarkHashMismatch(t, T0); return u; },
            () => { var (u, t) = Finalizing(); u.Fail(t, UploadFailureCodes.Denied, T0); return u; },
            () => { var u = Receiving(); u.Cancel("x", T0); return u; },
        };
        foreach (var make in factories)
        {
            var u = make(); var state = u.State; var token = FinalizeToken.New();
            Assert.True(u.IsTerminal);
            Assert.Equal(Transition.Rejected, u.Activate(new QuotaReservationId(Guid.NewGuid()), T0));
            Assert.Equal(Transition.Rejected, u.ReturnToReady(T0));
            Assert.Equal(Transition.Rejected, u.RecordProgress(1, T0));
            Assert.Equal(Transition.Rejected, u.ClaimFinalization(token, T0, Lease));
            Assert.Equal(Transition.Rejected, u.RecoverExpiredLease(T0.AddDays(1), false));
            Assert.Equal(Transition.Rejected, u.Commit(u.FinalizeToken ?? token, UploadResult.Created, null, node, T0, true));
            Assert.Equal(Transition.Rejected, u.Fail(token, UploadFailureCodes.Denied, T0));
            Assert.Equal(CancelOutcome.NoChange, u.Cancel("again", T0));
            Assert.Equal(state, u.State);
        }
    }
}
