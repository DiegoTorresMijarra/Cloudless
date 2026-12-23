using DeviceCloud.Ingest.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Ingest;

using Upload = DeviceCloud.Ingest.Domain.Upload;

/// <summary>State machine of an interactive upload (ingest.md 12.2, issue 0146).</summary>
public class InteractiveUploadTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    internal static Upload Interactive(Guid? user = null, Guid? batch = null, DateTimeOffset? now = null) =>
        Upload.RegisterInteractive(new NewInteractiveUpload(UploadId.New(), new UserId(user ?? Guid.NewGuid()),
            new CorrelationId(batch ?? Guid.NewGuid()), "c1", new NodeId(Guid.NewGuid()),
            new InteractiveItem("c1", "img", "b.jpg", "img/b.jpg", 10, T0.AddDays(-3), InteractiveNamePolicy.AddVersion, null), now ?? T0));

    [Fact]
    public void Starts_ready_without_device_reservation_or_hash()
    {
        var u = Interactive();
        Assert.Equal(UploadKind.Interactive, u.Kind);
        Assert.Equal(UploadState.Ready, u.State);
        Assert.Null(u.DeviceId);
        Assert.Null(u.QuotaReservationId);
        Assert.Null(u.Sha256);
        Assert.Equal(InteractiveNamePolicy.AddVersion, u.NamePolicy);
        Assert.Equal(("c1", "img", "b.jpg", "img/b.jpg"), (u.GrantKey, u.RelativeDirectory, u.FileName, u.NodePath));
        Assert.Equal((10L, 0L, T0), (u.Size, u.Offset, u.CreatedAt));
    }

    [Fact]
    public void A_backup_upload_keeps_its_kind_and_no_name_policy()
    {
        var u = UploadTests.NewUpload();
        Assert.Equal(UploadKind.Backup, u.Kind);
        Assert.Null(u.NamePolicy);
    }

    [Fact]
    public void No_device_ever_owns_an_interactive_upload() =>
        Assert.Equal(OwnerCheck.NotFound, Interactive().CheckOwner(new DeviceId(Guid.NewGuid())));

    [Fact]
    public void Cancel_and_grant_expiry_apply_to_a_ready_interactive_upload()
    {
        var u = Interactive();
        Assert.Equal(CancelOutcome.Cancelled, u.Cancel(CancelReasons.UserCancelled, T0));
        Assert.Equal(UploadState.Cancelled, u.State);
        Assert.Equal(CancelOutcome.NoChange, u.Cancel(CancelReasons.UserCancelled, T0));

        var old = Interactive();
        Assert.Equal(Transition.Applied, old.ExpireGrant(T0.AddHours(25), TimeSpan.FromHours(24)));
        Assert.Equal(UploadState.Cancelled, old.State);
    }
}
