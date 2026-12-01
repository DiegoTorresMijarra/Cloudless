using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0028, domain layer (ADR-0017): format, normalization and hash of the Device link code, and the Device that waits for its credential.</summary>
public sealed class LinkCodeFormatTests
{
    // Escenario: vinculación correcta ("K7QD-2M9X")
    [Theory]
    [InlineData("K7QD-2M9X", "K7QD2M9X")]
    [InlineData("k7qd-2m9x", "K7QD2M9X")]
    [InlineData("k7qd2m9x", "K7QD2M9X")]
    [InlineData("  K7QD-2M9X \n", "K7QD2M9X")]
    [InlineData("K7QD 2M9X", "K7QD2M9X")]
    public void The_code_is_normalized_to_uppercase_without_separators(string typed, string expected) =>
        Assert.Equal(expected, LinkCodeFormat.Normalize(typed));

    [Theory]
    [InlineData("O0O0-0O0O", "00000000")] // O is read as 0
    [InlineData("I1I1-L1L1", "11111111")] // I and L are read as 1
    [InlineData("i1l1-o0o0", "11110000")]
    public void Crockford_look_alikes_are_read_as_the_digits(string typed, string expected) =>
        Assert.Equal(expected, LinkCodeFormat.Normalize(typed));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("K7QD-2M9")]       // 7 symbols
    [InlineData("K7QD-2M9XA")]     // 9 symbols
    [InlineData("K7QD-2M9U")]      // U is not in the alphabet
    [InlineData("K7QD-2M9*")]
    [InlineData("K7QD--2M9")]      // 7 symbols after removing the hyphens
    [InlineData("ÁBCD-EFGH")]
    public void Text_that_cannot_be_a_code_does_not_normalize(string? typed) =>
        Assert.Null(LinkCodeFormat.Normalize(typed));

    [Fact]
    public void A_generated_code_has_8_symbols_of_the_alphabet_and_is_shown_as_XXXX_XXXX()
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 200; i++)
        {
            var code = LinkCodeFormat.Generate();
            Assert.Equal(8, code.Length);
            Assert.All(code, c => Assert.Contains(c, "0123456789ABCDEFGHJKMNPQRSTVWXYZ"));
            Assert.Equal(code, LinkCodeFormat.Normalize(LinkCodeFormat.Display(code)));
            Assert.Matches("^[0-9A-Z]{4}-[0-9A-Z]{4}$", LinkCodeFormat.Display(code));
            seen.Add(code);
        }
        Assert.True(seen.Count > 190, "the codes must be random");
    }

    [Fact]
    public void The_hash_is_of_the_normalized_code_and_is_not_the_code()
    {
        var typed = LinkCodeFormat.Normalize("k7qd-2m9x")!;
        Assert.Equal(LinkCodeFormat.Hash("K7QD2M9X"), LinkCodeFormat.Hash(typed));
        Assert.NotEqual(LinkCodeFormat.Hash("K7QD2M9Y"), LinkCodeFormat.Hash(typed));
        Assert.DoesNotContain("K7QD", LinkCodeFormat.Hash(typed).ToString());
    }

    [Fact]
    public void A_device_that_waits_for_its_credential_is_relink_required_until_it_gets_one()
    {
        var device = Device.Register(DeviceId.New(), UserId.New(), "  Portátil ", DevicePlatform.Linux, Fixtures.Now);
        Assert.Equal("Portátil", device.Name);
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);

        var session = SessionId.New();
        device.CompleteLink(session);

        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Equal(session, device.CredentialId);
        Assert.Null(device.RelinkedAt);
        Assert.Equal(Fixtures.Now, device.LinkedAt);
    }

    [Fact]
    public void A_device_cannot_complete_its_link_twice()
    {
        var device = Device.Register(DeviceId.New(), UserId.New(), "Portátil", DevicePlatform.Linux, Fixtures.Now);
        device.CompleteLink(SessionId.New());

        var ex = Assert.Throws<IdentityDomainException>(() => device.CompleteLink(SessionId.New()));
        Assert.Equal(IdentityErrorCodes.InvalidGrant, ex.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_device_needs_a_name(string? name)
    {
        var ex = Assert.Throws<IdentityDomainException>(() => Device.Register(DeviceId.New(), UserId.New(), name!, DevicePlatform.Linux, Fixtures.Now));
        Assert.Equal(IdentityErrorCodes.InvalidDeviceName, ex.Code);
    }

    [Fact]
    public void A_device_name_has_at_most_64_characters()
    {
        Device.Register(DeviceId.New(), UserId.New(), new string('a', 64), DevicePlatform.Linux, Fixtures.Now);
        var ex = Assert.Throws<IdentityDomainException>(() =>
            Device.Register(DeviceId.New(), UserId.New(), new string('a', 65), DevicePlatform.Linux, Fixtures.Now));
        Assert.Equal(IdentityErrorCodes.InvalidDeviceName, ex.Code);
    }
}
