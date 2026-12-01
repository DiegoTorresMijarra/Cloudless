using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

public class DeviceTests
{
    private static readonly UserId Owner = UserId.New();

    private static Device Linked(DevicePlatform platform = DevicePlatform.Windows) =>
        Device.Link(DeviceId.New(), Owner, "Laptop", platform, SessionId.New(), Fixtures.Now);

    private static Device RelinkRequired()
    {
        var device = Linked();
        device.OnRefreshReuseDetected(device.CredentialId!.Value);
        return device;
    }

    private static string Code(Action act) => Assert.Throws<IdentityDomainException>(act).Code;

    [Fact]
    public void A_linked_device_is_active()
    {
        var device = Linked();
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Null(device.RelinkedAt);
    }

    [Fact]
    public void Status_is_derived_from_revocation_and_credential()
    {
        var device = Linked();
        Assert.Equal(DeviceStatus.Active, device.Status);

        device.OnRefreshReuseDetected(device.CredentialId!.Value);
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);

        device.Revoke(Owner, Fixtures.Now);
        Assert.Equal(DeviceStatus.Revoked, device.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Blank_names_are_rejected(string name) =>
        Assert.Equal(IdentityErrorCodes.InvalidDeviceName, Code(() =>
            Device.Link(DeviceId.New(), Owner, name, DevicePlatform.Linux, SessionId.New(), Fixtures.Now)));

    [Fact]
    public void Rename_validates_and_trims()
    {
        var device = Linked();
        device.Rename("  Office PC ");
        Assert.Equal("Office PC", device.Name);
        Assert.Equal(IdentityErrorCodes.InvalidDeviceName, Code(() => device.Rename(new string('x', 101))));
    }

    [Fact]
    public void A_revoked_device_cannot_be_revoked_again_nor_relinked()
    {
        var device = Linked();
        var session = device.CredentialId;

        Assert.Equal(session, device.Revoke(Owner, Fixtures.Now));
        Assert.Equal(IdentityErrorCodes.DeviceAlreadyRevoked, Code(() => device.Revoke(Owner, Fixtures.Now)));
        Assert.Equal(IdentityErrorCodes.InvalidGrant, Code(() => device.Relink(SessionId.New(), Fixtures.Now)));
        Assert.Equal(DeviceStatus.Revoked, device.Status);
    }

    [Fact]
    public void A_revoked_device_that_lost_its_credential_stays_revoked()
    {
        var device = RelinkRequired();
        device.Revoke(Owner, Fixtures.Now);
        Assert.Equal(DeviceStatus.Revoked, device.Status);
        Assert.False(device.OnRefreshReuseDetected(SessionId.New()));
    }

    // Q64: la reutilización solo anula la credencial si coincide con la Sesión vigente
    [Fact]
    public void Reuse_on_an_old_session_does_not_touch_the_current_credential()
    {
        var device = Linked();
        Assert.False(device.OnRefreshReuseDetected(SessionId.New()));
        Assert.Equal(DeviceStatus.Active, device.Status);

        Assert.True(device.OnRefreshReuseDetected(device.CredentialId!.Value));
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
    }

    [Fact]
    public void Relink_keeps_identity_and_sets_the_new_credential()
    {
        var device = Linked();
        var (name, linkedAt) = (device.Name, device.LinkedAt);
        device.OnRefreshReuseDetected(device.CredentialId!.Value);
        var fresh = SessionId.New();

        device.Relink(fresh, Fixtures.Now.AddDays(3));

        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Equal(fresh, device.CredentialId);
        Assert.Equal(Fixtures.Now.AddDays(3), device.RelinkedAt);
        Assert.Equal(linkedAt, device.LinkedAt);
        Assert.Equal(name, device.Name);
    }

    [Fact]
    public void An_active_device_cannot_be_relinked()
    {
        Assert.Equal(IdentityErrorCodes.InvalidGrant, Code(() => Linked().Relink(SessionId.New(), Fixtures.Now)));
    }

    [Fact]
    public void Relink_code_issuance_is_for_the_owner_of_a_relink_required_device_only()
    {
        var needsRelink = RelinkRequired();
        needsRelink.EnsureRelinkCodeCanBeIssuedBy(Owner);

        Assert.Equal(IdentityErrorCodes.DeviceNotFound, Code(() => needsRelink.EnsureRelinkCodeCanBeIssuedBy(UserId.New())));
        Assert.Equal(IdentityErrorCodes.DeviceNotRelinkRequired, Code(() => Linked().EnsureRelinkCodeCanBeIssuedBy(Owner)));

        var revoked = Linked();
        revoked.Revoke(Owner, Fixtures.Now);
        Assert.Equal(IdentityErrorCodes.DeviceNotRelinkRequired, Code(() => revoked.EnsureRelinkCodeCanBeIssuedBy(Owner)));
    }

    [Fact]
    public void Redeeming_a_relink_code_checks_state_owner_and_platform()
    {
        var device = RelinkRequired();
        device.EnsureRelinkableBy(Owner, DevicePlatform.Windows);

        Assert.Equal(IdentityErrorCodes.InvalidGrant, Code(() => device.EnsureRelinkableBy(UserId.New(), DevicePlatform.Windows)));
        Assert.Equal(IdentityErrorCodes.InvalidGrant, Code(() => device.EnsureRelinkableBy(Owner, DevicePlatform.Android)));
        Assert.Equal(IdentityErrorCodes.InvalidGrant, Code(() => Linked().EnsureRelinkableBy(Owner, DevicePlatform.Windows)));
    }

    [Fact]
    public void Force_relink_drops_the_credential_and_returns_the_session_to_revoke()
    {
        var device = Linked();
        var session = device.CredentialId!.Value;

        Assert.Equal(session, device.ForceRelink(Owner));

        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
        Assert.Null(device.CredentialId);
    }

    [Fact]
    public void Force_relink_is_owner_only_and_needs_an_active_device()
    {
        Assert.Equal(IdentityErrorCodes.DeviceNotFound, Code(() => Linked().ForceRelink(UserId.New())));
        Assert.Equal(IdentityErrorCodes.DeviceNotActive, Code(() => RelinkRequired().ForceRelink(Owner)));

        var revoked = Linked();
        revoked.Revoke(Owner, Fixtures.Now);
        Assert.Equal(IdentityErrorCodes.DeviceNotActive, Code(() => revoked.ForceRelink(Owner)));
    }

    [Fact]
    public void Last_seen_is_refreshed_at_most_once_a_minute()
    {
        var device = Linked();
        Assert.True(device.TouchLastSeen(Fixtures.Now));
        Assert.False(device.TouchLastSeen(Fixtures.Now.AddSeconds(59)));
        Assert.True(device.TouchLastSeen(Fixtures.Now.AddSeconds(60)));
        Assert.Equal(Fixtures.Now.AddSeconds(60), device.LastSeenAt);
    }
}
