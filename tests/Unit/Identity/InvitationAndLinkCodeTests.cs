using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using System.Security.Cryptography;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

internal static class Fixtures
{
    public static readonly DateTimeOffset Now = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    public static SecretHash Hash(string secret) =>
        SecretHash.FromBytes(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)));
}

public class InvitationTests
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(72);

    private static Invitation New(InvitationPurpose purpose = InvitationPurpose.Activation) =>
        Invitation.Issue(InvitationId.New(), UserId.New(), purpose, Fixtures.Hash("s"), UserId.New(), Fixtures.Now, Lifetime);

    [Fact]
    public void A_fresh_invitation_is_valid_until_it_expires_and_can_be_consumed_once()
    {
        var invitation = New();
        Assert.Equal(Fixtures.Now + Lifetime, invitation.ExpiresAt);
        Assert.True(invitation.IsValid(Fixtures.Now + Lifetime - TimeSpan.FromTicks(1)));

        invitation.Consume(Fixtures.Now.AddHours(1));

        Assert.Equal(Fixtures.Now.AddHours(1), invitation.ConsumedAt);
        Assert.False(invitation.IsValid(Fixtures.Now.AddHours(2)));
    }

    // Escenario: Invitación consumida o caducada
    [Fact]
    public void Consuming_twice_fails_and_keeps_the_first_consumption()
    {
        var invitation = New();
        invitation.Consume(Fixtures.Now.AddHours(1));

        var ex = Assert.Throws<IdentityDomainException>(() => invitation.Consume(Fixtures.Now.AddHours(2)));

        Assert.Equal(IdentityErrorCodes.InvitationInvalid, ex.Code);
        Assert.Equal(Fixtures.Now.AddHours(1), invitation.ConsumedAt);
    }

    [Theory]
    [InlineData(72)]
    [InlineData(500)]
    public void An_expired_invitation_fails_and_its_state_does_not_change(int hours)
    {
        var invitation = New(InvitationPurpose.PasswordReset);

        var ex = Assert.Throws<IdentityDomainException>(() => invitation.Consume(Fixtures.Now.AddHours(hours)));

        Assert.Equal(IdentityErrorCodes.InvitationInvalid, ex.Code);
        Assert.Null(invitation.ConsumedAt);
        Assert.Null(invitation.InvalidatedAt);
    }

    [Fact]
    public void An_invalidated_invitation_cannot_be_consumed()
    {
        var invitation = New();
        invitation.Invalidate(Fixtures.Now.AddMinutes(1));
        Assert.Equal(IdentityErrorCodes.InvitationInvalid,
            Assert.Throws<IdentityDomainException>(() => invitation.Consume(Fixtures.Now.AddMinutes(2))).Code);
    }

    [Fact]
    public void Invalidating_a_consumed_invitation_leaves_it_untouched()
    {
        var invitation = New();
        invitation.Consume(Fixtures.Now.AddMinutes(1));
        invitation.Invalidate(Fixtures.Now.AddMinutes(2));
        Assert.Null(invitation.InvalidatedAt);
    }

    [Fact]
    public void Lifetime_must_be_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Invitation.Issue(InvitationId.New(), UserId.New(),
            InvitationPurpose.Activation, Fixtures.Hash("s"), UserId.New(), Fixtures.Now, TimeSpan.Zero));
    }
}

public class DeviceLinkCodeTests
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private static DeviceLinkCode New(DeviceId? target = null) =>
        DeviceLinkCode.Issue(DeviceLinkCodeId.New(), UserId.New(), Fixtures.Hash("c"), Fixtures.Now, Lifetime, target);

    [Fact]
    public void A_code_is_redeemed_once_and_records_the_device()
    {
        var code = New();
        var device = DeviceId.New();

        code.Redeem(Fixtures.Now.AddMinutes(1), device);

        Assert.Equal(device, code.RedeemedDeviceId);
        Assert.Equal(IdentityErrorCodes.InvalidGrant,
            Assert.Throws<IdentityDomainException>(() => code.Redeem(Fixtures.Now.AddMinutes(2), DeviceId.New())).Code);
        Assert.Equal(device, code.RedeemedDeviceId);
    }

    [Fact]
    public void An_expired_code_fails_with_invalid_grant_and_does_not_change()
    {
        var code = New();
        var ex = Assert.Throws<IdentityDomainException>(() => code.Redeem(Fixtures.Now + Lifetime, DeviceId.New()));
        Assert.Equal(IdentityErrorCodes.InvalidGrant, ex.Code);
        Assert.Null(code.RedeemedAt);
    }

    [Fact]
    public void An_invalidated_code_fails()
    {
        var code = New();
        code.Invalidate(Fixtures.Now.AddMinutes(1));
        Assert.Throws<IdentityDomainException>(() => code.Redeem(Fixtures.Now.AddMinutes(2), DeviceId.New()));
    }

    [Fact]
    public void A_relink_code_only_redeems_for_its_target_device()
    {
        var target = DeviceId.New();
        var code = New(target);
        Assert.True(code.IsRelinkCode);

        Assert.Throws<IdentityDomainException>(() => code.Redeem(Fixtures.Now.AddMinutes(1), DeviceId.New()));
        Assert.Null(code.RedeemedAt);

        code.Redeem(Fixtures.Now.AddMinutes(1), target);
        Assert.Equal(target, code.RedeemedDeviceId);
    }

    [Fact]
    public void Installation_is_the_single_row()
    {
        var installation = Installation.Complete(UserId.New(), Fixtures.Now);
        Assert.Equal(1, installation.Id);
        Assert.Equal(Fixtures.Now, installation.CompletedAt);
    }
}
