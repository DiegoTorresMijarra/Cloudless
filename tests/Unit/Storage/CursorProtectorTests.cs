using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0139: a cursor is encrypted, authenticated, bound to route, user and query, and expires (storage.md 12.2).</summary>
public sealed class CursorProtectorTests
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
    private readonly DataProtectionCursorProtector _sut;
    private readonly Guid _user = Guid.NewGuid();

    public CursorProtectorTests() => _sut = new DataProtectionCursorProtector(new EphemeralDataProtectionProvider(), _time);

    private string Protect(string position = "PRIVADO-2024") => _sut.Protect(CursorPurpose.Children, _user, "folder", position, Lifetime);

    [Fact]
    public void The_position_round_trips_and_is_not_visible_in_the_cursor()
    {
        var cursor = Protect();

        Assert.Equal("PRIVADO-2024", _sut.Unprotect(CursorPurpose.Children, _user, "folder", cursor));
        var raw = Convert.FromBase64String(cursor.Replace('-', '+').Replace('_', '/').PadRight(cursor.Length + (4 - cursor.Length % 4) % 4, '='));
        foreach (var text in new[] { cursor, System.Text.Encoding.UTF8.GetString(raw), System.Text.Encoding.Unicode.GetString(raw) })
            Assert.DoesNotContain("PRIVADO-2024", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_cursor_of_another_route_user_or_query_is_rejected()
    {
        var cursor = Protect();

        Assert.Null(_sut.Unprotect(CursorPurpose.Trash, _user, "folder", cursor));
        Assert.Null(_sut.Unprotect(CursorPurpose.Children, Guid.NewGuid(), "folder", cursor));
        Assert.Null(_sut.Unprotect(CursorPurpose.Children, _user, "other", cursor));
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("not base64 !!")]
    [InlineData("UFJJVkFETy0yMDI0")]
    public void A_made_up_or_tampered_cursor_is_rejected(string forged)
    {
        var cursor = Protect();
        var tampered = cursor[..^8] + (cursor[^8] == 'A' ? 'B' : 'A') + cursor[^7..];

        Assert.Null(_sut.Unprotect(CursorPurpose.Children, _user, "folder", forged));
        Assert.Null(_sut.Unprotect(CursorPurpose.Children, _user, "folder", tampered));
    }

    [Fact]
    public void A_cursor_expires_after_its_lifetime()
    {
        var cursor = Protect();

        _time.Advance(Lifetime - TimeSpan.FromSeconds(1));
        Assert.NotNull(_sut.Unprotect(CursorPurpose.Children, _user, "folder", cursor));
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(_sut.Unprotect(CursorPurpose.Children, _user, "folder", cursor));
    }
}
