using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using CsCheck;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

public class UserTests
{
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero));

    internal static User ActiveUser(DateTimeOffset now, string name = "alice", GlobalRole role = GlobalRole.User)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), "Alice", role, null, now);
        user.Activate(now);
        return user;
    }

    private User FailTimes(User user, int times)
    {
        for (var i = 0; i < times; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), Lockout);
        return user;
    }

    // Escenario: bloqueo al quinto fallo
    [Fact]
    public void Fifth_failure_locks_the_user_until_now_plus_duration()
    {
        var user = FailTimes(ActiveUser(_clock.GetUtcNow()), 4);
        Assert.False(user.IsLockedOut(_clock.GetUtcNow()));

        var locked = user.RegisterFailedLogin(_clock.GetUtcNow(), Lockout);

        Assert.True(locked);
        Assert.Equal(_clock.GetUtcNow() + Lockout, user.LockoutEndsAt);
        Assert.False(user.CanAuthenticate(_clock.GetUtcNow()));
        Assert.False(user.CanAuthenticate(_clock.GetUtcNow() + Lockout - TimeSpan.FromSeconds(1)));
        Assert.True(user.CanAuthenticate(_clock.GetUtcNow() + Lockout));
        Assert.Equal(0, user.FailedLoginCount);
    }

    [Fact]
    public void Failures_during_a_lockout_are_not_counted_and_do_not_extend_it()
    {
        var user = FailTimes(ActiveUser(_clock.GetUtcNow()), 5);
        var endsAt = user.LockoutEndsAt;

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(user.RegisterFailedLogin(_clock.GetUtcNow(), Lockout));

        Assert.Equal(0, user.FailedLoginCount);
        Assert.Equal(endsAt, user.LockoutEndsAt);
    }

    [Fact]
    public void After_the_lockout_expires_counting_starts_from_zero()
    {
        var user = FailTimes(ActiveUser(_clock.GetUtcNow()), 5);
        _clock.Advance(Lockout);

        Assert.False(user.RegisterFailedLogin(_clock.GetUtcNow(), Lockout));

        Assert.Equal(1, user.FailedLoginCount);
        Assert.Null(user.LockoutEndsAt);
    }

    // Escenario: un login correcto reinicia el contador
    [Fact]
    public void Successful_login_resets_the_counter()
    {
        var user = FailTimes(ActiveUser(_clock.GetUtcNow()), 3);
        Assert.Equal(3, user.FailedLoginCount);

        user.RegisterSuccessfulLogin();

        Assert.Equal(0, user.FailedLoginCount);
    }

    [Fact]
    public void Unlock_clears_counter_and_lockout()
    {
        var user = FailTimes(ActiveUser(_clock.GetUtcNow()), 5);
        user.Unlock();
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Null(user.LockoutEndsAt);
        Assert.True(user.CanAuthenticate(_clock.GetUtcNow()));
    }

    [Fact]
    public void Lockout_duration_must_be_positive()
    {
        var user = ActiveUser(_clock.GetUtcNow());
        Assert.Throws<ArgumentOutOfRangeException>(() => user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.Zero));
    }

    [Theory]
    [InlineData(UserStatus.PendingActivation)]
    [InlineData(UserStatus.Deactivated)]
    public void Only_active_users_can_authenticate(UserStatus status)
    {
        var user = User.Create(UserId.New(), UserName.Create("bob"), "Bob", GlobalRole.User, null, _clock.GetUtcNow());
        if (status == UserStatus.Deactivated) user.Deactivate(UserId.New(), _clock.GetUtcNow());
        Assert.Equal(status, user.Status);
        Assert.False(user.CanAuthenticate(_clock.GetUtcNow()));
    }

    [Fact]
    public void New_user_is_pending_and_superadmin_of_the_setup_is_active()
    {
        var now = _clock.GetUtcNow();
        var pending = User.Create(UserId.New(), UserName.Create("carol"), "Carol", GlobalRole.User, UserId.New(), now);
        var root = User.CreateSuperadmin(UserId.New(), UserName.Create("root"), "Root", now);

        Assert.Equal(UserStatus.PendingActivation, pending.Status);
        Assert.Null(pending.ActivatedAt);
        Assert.Equal(UserStatus.Active, root.Status);
        Assert.Equal(GlobalRole.Superadmin, root.Role);
        Assert.Equal(now, root.ActivatedAt);
    }

    [Fact]
    public void Activate_only_works_from_pending()
    {
        var user = ActiveUser(_clock.GetUtcNow());
        var ex = Assert.Throws<IdentityDomainException>(() => user.Activate(_clock.GetUtcNow()));
        Assert.Equal(IdentityErrorCodes.UserNotPending, ex.Code);
    }

    // SecurityStamp: cambia con rol, desactivación y restablecimiento
    [Fact]
    public void Role_change_regenerates_the_security_stamp_only_when_it_changes()
    {
        var user = ActiveUser(_clock.GetUtcNow());
        var stamp = user.SecurityStamp;

        user.ChangeRole(GlobalRole.User);
        Assert.Equal(stamp, user.SecurityStamp);

        user.ChangeRole(GlobalRole.Admin);
        Assert.NotEqual(stamp, user.SecurityStamp);
        Assert.Equal(GlobalRole.Admin, user.Role);
    }

    [Fact]
    public void Deactivation_regenerates_the_security_stamp_and_records_who_and_when()
    {
        var user = ActiveUser(_clock.GetUtcNow());
        var stamp = user.SecurityStamp;
        var by = UserId.New();

        user.Deactivate(by, _clock.GetUtcNow());

        Assert.NotEqual(stamp, user.SecurityStamp);
        Assert.Equal(UserStatus.Deactivated, user.Status);
        Assert.Equal(by, user.DeactivatedByUserId);
        Assert.Equal(_clock.GetUtcNow(), user.DeactivatedAt);
    }

    [Fact]
    public void Accepting_a_password_reset_regenerates_the_stamp_and_unlocks()
    {
        var user = FailTimes(ActiveUser(_clock.GetUtcNow()), 5);
        var stamp = user.SecurityStamp;

        user.AcceptPasswordReset();

        Assert.NotEqual(stamp, user.SecurityStamp);
        Assert.True(user.CanAuthenticate(_clock.GetUtcNow()));
    }

    [Fact]
    public void Profile_update_and_login_bookkeeping_never_touch_the_security_stamp()
    {
        var user = ActiveUser(_clock.GetUtcNow());
        var stamp = user.SecurityStamp;

        user.UpdateProfile("Alice B.");
        FailTimes(user, 2);
        user.RegisterSuccessfulLogin();

        Assert.Equal(stamp, user.SecurityStamp);
    }

    [Fact]
    public void Reactivation_goes_back_to_active_or_pending_depending_on_the_password()
    {
        var withPassword = ActiveUser(_clock.GetUtcNow());
        withPassword.Deactivate(UserId.New(), _clock.GetUtcNow());
        withPassword.Reactivate(hasPassword: true);
        Assert.Equal(UserStatus.Active, withPassword.Status);
        Assert.Null(withPassword.DeactivatedAt);

        var without = User.Create(UserId.New(), UserName.Create("dave"), "Dave", GlobalRole.User, null, _clock.GetUtcNow());
        without.Deactivate(UserId.New(), _clock.GetUtcNow());
        without.Reactivate(hasPassword: false);
        Assert.Equal(UserStatus.PendingActivation, without.Status);
    }

    [Fact]
    public void Reactivate_requires_a_deactivated_user_and_deactivate_is_not_repeatable()
    {
        var user = ActiveUser(_clock.GetUtcNow());
        Assert.Equal(IdentityErrorCodes.UserNotDeactivated,
            Assert.Throws<IdentityDomainException>(() => user.Reactivate(true)).Code);

        user.Deactivate(UserId.New(), _clock.GetUtcNow());
        Assert.Equal(IdentityErrorCodes.UserNotActive,
            Assert.Throws<IdentityDomainException>(() => user.Deactivate(UserId.New(), _clock.GetUtcNow())).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad\nname")]
    public void Invalid_display_names_are_rejected(string displayName)
    {
        var ex = Assert.Throws<IdentityDomainException>(() =>
            User.Create(UserId.New(), UserName.Create("erin"), displayName, GlobalRole.User, null, _clock.GetUtcNow()));
        Assert.Equal(IdentityErrorCodes.InvalidDisplayName, ex.Code);
    }

    // Propiedades (CsCheck) del bloqueo
    [Fact]
    public void Property_a_lockout_starts_exactly_every_fifth_failure_outside_a_lockout()
    {
        var now = _clock.GetUtcNow();
        Gen.Int[1, 200].Sample(n =>
        {
            var user = ActiveUser(now);
            var locks = 0;
            for (var i = 0; i < n; i++)
            {
                // Jump past each lockout so every call is outside one.
                var at = now + TimeSpan.FromHours(i);
                if (user.RegisterFailedLogin(at, Lockout)) locks++;
            }
            return locks == n / 5 && user.FailedLoginCount == n % 5;
        });
    }

    [Fact]
    public void Property_a_locked_user_never_authenticates_before_the_end_and_always_after()
    {
        var now = _clock.GetUtcNow();
        Gen.Int[1, 24 * 60].Select(Gen.Int[0, 24 * 60 * 2]).Sample((minutes, probe) =>
        {
            var user = FailTimes(ActiveUser(now), 5);
            // FailTimes uses the fake clock; rebuild with a custom duration to vary it.
            var u = ActiveUser(now);
            for (var i = 0; i < 5; i++) u.RegisterFailedLogin(now, TimeSpan.FromMinutes(minutes));
            var at = now + TimeSpan.FromMinutes(probe);
            return u.CanAuthenticate(at) == (probe >= minutes) && !user.CanAuthenticate(now);
        });
    }

    [Fact]
    public void Property_a_successful_login_always_leaves_the_counter_at_zero()
    {
        var now = _clock.GetUtcNow();
        Gen.Int[0, 4].Sample(failures =>
        {
            var user = ActiveUser(now);
            for (var i = 0; i < failures; i++) user.RegisterFailedLogin(now, Lockout);
            user.RegisterSuccessfulLogin();
            return user.FailedLoginCount == 0 && user.LockoutEndsAt is null;
        });
    }
}
